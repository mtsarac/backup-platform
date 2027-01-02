#!/usr/bin/env python3
import argparse
import datetime
import importlib.util
import json
import os
import pathlib
import re
import release_assets
import subprocess
import tempfile
import time
import urllib.parse

RELEASE_BRANCH = re.compile(r'^release/v(0\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?:-[0-9]+)?$')
TESTED_COMMIT = re.compile(r'^Tested commit: ([0-9a-f]{40})\r?$', re.M)


def changelog():
    path = pathlib.Path(__file__).with_name('generate-changelog.py')
    spec = importlib.util.spec_from_file_location('generate_changelog', path)
    loaded = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(loaded)
    return loaded


def run(*args, check=True):
    result = subprocess.run(args, capture_output=True, text=True)
    if check and result.returncode:
        message = (result.stderr or result.stdout or '').strip()
        raise SystemExit(f'{" ".join(args)} failed: {message}')
    return result


def git(*args, check=True):
    return run('git', *args, check=check).stdout


def git_ok(*args):
    return run('git', *args, check=False).returncode == 0


def gh(*args, check=True):
    return run('gh', *args, check=check).stdout


def gh_ok(*args):
    result = run('gh', *args, check=False)
    return result.stdout if result.returncode == 0 else None


def output(key, value):
    path = os.environ.get('GITHUB_OUTPUT')
    if path:
        with open(path, 'a', encoding='utf-8') as handle:
            handle.write(f'{key}={value}\n')


def repository():
    repo = os.environ.get('GITHUB_REPOSITORY', '')
    if not repo:
        raise SystemExit('GITHUB_REPOSITORY is not set')
    return repo


def latest_tag(module):
    tags = [tag for tag in git('tag', '--list').splitlines() if module.TAG.fullmatch(tag)]
    return max(tags, key=lambda tag: module.numbers(tag[1:])) if tags else None


def repository_owner():
    return repository().split('/')[0]


def release_pull_requests(repo, state):
    data = gh('pr', 'list', '--repo', repo, '--state', state, '--base', 'main', '--limit', '100',
              '--json', 'number,url,state,isDraft,body,headRefName,isCrossRepository,author,mergeCommit')
    return json.loads(data)


def release_prs(items):
    result = []
    for item in items:
        match = RELEASE_BRANCH.fullmatch(item['headRefName'])
        author = (item.get('author') or {}).get('login')
        if match and not item.get('isCrossRepository') and author == repository_owner():
            result.append(dict(item, version=match.group(1)))
    return result


def release_pull_request(items, merged=None, branch=None, version=None):
    for item in release_prs(items):
        if branch is not None and item['headRefName'] != branch:
            continue
        if version is not None and item['version'] != version:
            continue
        if merged is not None and (item.get('mergeCommit') or {}).get('oid') != merged:
            continue
        return item
    return None


def tested_commit(pull):
    found = TESTED_COMMIT.search(pull.get('body') or '')
    if not found:
        raise SystemExit(f'release pull request {pull["url"]} does not name its tested commit')
    return found.group(1)


def release_body(version, tested, reason):
    return (
        f'Release v{version}\n\n'
        f'Tested commit: {tested}\n'
        f'Version reason: {reason}\n\n'
        'Merging this pull request starts the tag and the publish in Finish release.\n'
    )


def print_pull_request_link(branch, version, tested, reason):
    title = urllib.parse.quote(f'chore(release): v{version}')
    body = urllib.parse.quote(release_body(version, tested, reason))
    link = f'https://github.com/{repository()}/compare/main...{branch}?quick_pull=1&title={title}&body={body}'
    line = f'Open the release pull request for {branch}: {link}'
    summary = os.environ.get('GITHUB_STEP_SUMMARY')
    if summary:
        with open(summary, 'a', encoding='utf-8') as handle:
            handle.write(f'### Release v{version}\n\n{line}\n')
    print(line)


def remote_branch(branch):
    lines = run('git', 'ls-remote', '--heads', 'origin', f'refs/heads/{branch}').stdout.split()
    return lines[0] if lines else None


def workflow_runs(repo, workflow, sha):
    data = gh('api', f'repos/{repo}/actions/workflows/{workflow}/runs?head_sha={sha}&per_page=100')
    return json.loads(data)['workflow_runs']


def run_state(repo, run_id):
    return json.loads(gh('run', 'view', str(run_id), '--repo', repo, '--json', 'status,conclusion'))


def wait_run(repo, run_id, deadline, poll_seconds):
    while True:
        state = run_state(repo, run_id)
        if state['status'] == 'completed':
            return state
        if time.time() >= deadline:
            return {'status': 'timeout', 'conclusion': 'timeout'}
        time.sleep(poll_seconds)


def guard(args):
    if args.ref != 'refs/heads/main':
        raise SystemExit(f'Cut release must run from main, not {args.ref}')
    if args.actor != args.owner:
        raise SystemExit(f'Only {args.owner} may cut a release, not {args.actor}')


def plan(args):
    module = changelog()
    sha = git('rev-parse', f'{args.sha}^{{commit}}').strip()
    if not git_ok('merge-base', '--is-ancestor', sha, 'origin/main'):
        raise SystemExit(f'{sha} is not on main')
    if args.require_main_head:
        head = git('rev-parse', 'origin/main').strip()
        if sha != head:
            raise SystemExit(f'{sha} is not the current main HEAD ({head}); press again on the tested commit')
    previous = module.previous_tag(sha)
    grouped, maintenance, best = module.collect(previous or '', sha)
    version, reason = module.plan_version(previous, args.bump, best, args.next_version)
    date = args.date or datetime.date.today().isoformat()
    path = pathlib.Path('CHANGELOG.md')
    text = path.read_text() if path.exists() else ''
    section = module.planned_section(text, version, date, grouped, maintenance)
    print(f'previous-tag: {previous or "none"}')
    print(f'version: {version}')
    print(f'reason: {reason}')
    print(section, end='')
    output('version', version)
    output('previous-tag', previous or '')
    output('reason', reason)
    print('Rehearse before cutting: gh workflow enable release.yml; gh workflow run release.yml --ref main -f publish=false; gh workflow disable release.yml; enable release.yml again for the cut')


def preflight(args):
    repo = repository()
    for name in ('release.yml', 'nightly.yml'):
        state = gh('api', f'repos/{repo}/actions/workflows/{name}', '--jq', '.state').strip()
        if state != 'active':
            raise SystemExit(f'{name} is {state}. Enable it with: gh workflow enable {name}')
    module = changelog()
    tag = latest_tag(module)
    if not tag:
        return
    section = module.extract(pathlib.Path('CHANGELOG.md').read_text(), tag[1:])
    if not section:
        return
    release = gh_ok('release', 'view', tag, '--repo', repo, '--json', 'isDraft')
    if release is None or json.loads(release)['isDraft']:
        raise SystemExit(f'cut for {tag} is unfinished; resume with: gh workflow run release.yml --ref {tag} -f publish=true')
    print(f'previous cut {tag} is published')


def next_release_branch(version):
    branch = f'release/v{version}'
    index = 2
    while remote_branch(branch):
        branch = f'release/v{version}-{index}'
        index += 1
    return branch


def write(args):
    module = changelog()
    repo = repository()
    git('fetch', 'origin')
    head = git('rev-parse', 'origin/main').strip()
    if head != args.sha:
        raise SystemExit(f'main is at {head}, not {args.sha}; press again on the current main HEAD')
    previous = module.previous_tag(args.sha)
    grouped, maintenance, best = module.collect(previous or '', args.sha)
    version, reason = module.plan_version(previous, args.bump, best, args.next_version)
    if args.expect_version and version != args.expect_version:
        raise SystemExit(f'planned {args.expect_version} but the range now gives {version}; press again')
    merged = release_pull_request(release_pull_requests(repo, 'merged'), merged=args.sha, version=version)
    if merged:
        tested = tested_commit(merged)
        names = git('diff', '--name-only', f'{tested}..{args.sha}').split()
        if names != ['CHANGELOG.md']:
            raise SystemExit(f'merged release pull request {merged["url"]} changes {", ".join(names)}, not only CHANGELOG.md; sort it out by hand before cutting again')
        print(f'{merged["headRefName"]} is already merged at {args.sha}; run Finish release to tag and publish it')
        output('merged', 'true')
        return
    branch = f'release/v{version}'
    if remote_branch(branch):
        base = git('merge-base', args.sha, f'refs/remotes/origin/{branch}').strip()
        names = git('diff', '--name-only', f'{args.sha}..refs/remotes/origin/{branch}').split()
        text = git('show', f'refs/remotes/origin/{branch}:CHANGELOG.md')
        path = pathlib.Path('CHANGELOG.md')
        planned = module.planned_section(path.read_text() if path.exists() else '', version, args.date, grouped, maintenance)
        old = module.extract(text, version)
        if base != args.sha:
            problem = f'{branch} stands on {base}, not the tested commit {args.sha}'
        elif names != ['CHANGELOG.md']:
            problem = f'{branch} changes {", ".join(names)}, not only CHANGELOG.md'
        elif not old or old.split('\n', 1)[1].strip() != planned.split('\n', 1)[1].strip():
            problem = f'{branch} carries a different changelog'
        else:
            print_pull_request_link(branch, version, args.sha, reason)
            output('version', version)
            output('branch', branch)
            output('tested-sha', args.sha)
            return
        if release_pull_request(release_pull_requests(repo, 'merged'), branch=branch):
            branch = next_release_branch(version)
            print(f'{problem}; its pull request is merged, so the next cut uses {branch}')
        else:
            pull = release_pull_request(release_pull_requests(repo, 'open'), branch=branch)
            where = f' and {pull["url"]} is open' if pull else ''
            raise SystemExit(f'{problem}{where}; delete it with: git push origin --delete {branch}, then run again')
    git('checkout', '--detach', args.sha)
    changed = module.write_section('CHANGELOG.md', version, args.date, grouped, maintenance)
    if not changed:
        raise SystemExit(f'{branch} does not exist and CHANGELOG.md already has the {version} section; delete that section or the tag first')
    names = git('diff', '--name-only').split()
    if names != ['CHANGELOG.md']:
        raise SystemExit(f'the release write touched {names}, expected only CHANGELOG.md')
    git('add', 'CHANGELOG.md')
    git('-c', 'user.name=mtsarac', '-c', 'user.email=mtsarac03@gmail.com', 'commit', '-m', f'chore(release): v{version}')
    git('push', 'origin', f'HEAD:refs/heads/{branch}')
    print_pull_request_link(branch, version, args.sha, reason)
    output('version', version)
    output('branch', branch)
    output('tested-sha', args.sha)


def pending_release(items):
    for item in release_prs(items):
        tag = f'v{item["version"]}'
        if git('tag', '--list', tag).strip():
            continue
        commit = (item.get('mergeCommit') or {}).get('oid')
        print(f'release {tag} was merged at {commit} but is not tagged; start Finish release with sha={commit}')
        return


def resume(args):
    repo = repository()
    sha = git('rev-parse', f'{args.sha}^{{commit}}').strip()
    merged = release_pull_requests(repo, 'merged')
    pull = release_pull_request(merged, merged=sha)
    if not pull:
        print(f'no merged release pull request at {sha}; nothing to do')
        pending_release(merged)
        output('resumed', 'false')
        return
    tag = f'v{pull["version"]}'
    existing = remote_tag(tag)
    if existing:
        if existing != sha:
            raise SystemExit(f'{tag} already exists at {existing}, not {sha}; delete it or sort it out by hand')
        print(f'{tag} is already tagged; nothing to resume here (resume its Release with: gh workflow run release.yml --ref {tag} -f publish=true)')
        output('resumed', 'false')
        return
    for item in release_prs(merged):
        commit = (item.get('mergeCommit') or {}).get('oid')
        if commit != sha and git_ok('merge-base', '--is-ancestor', sha, commit):
            print(f'a newer release {item["version"]} was merged at {commit}; nothing to do here')
            output('resumed', 'false')
            return
    tested = tested_commit(pull)
    names = git('diff', '--name-only', f'{tested}..{sha}').split()
    if names != ['CHANGELOG.md']:
        raise SystemExit(f'{tested} to {sha} changes {", ".join(names)}, not only CHANGELOG.md; restore the release branch to the tested commit plus CHANGELOG.md and run again')
    output('resumed', 'true')
    output('version', pull['version'])
    output('sha', sha)
    print(f'resuming release {tag} at {sha}')


def nightly(args):
    repo = repository()
    branch = f'release-nightly/v{args.version}'
    deadline = time.time() + args.timeout_minutes * 60
    runs = workflow_runs(repo, 'nightly.yml', args.sha)
    success = [item for item in runs if item['status'] == 'completed' and item['conclusion'] == 'success']
    if success:
        print(f'Reusing Nightly run {success[0]["id"]}: {success[0]["html_url"]}')
        return
    active = [item for item in runs if item['status'] != 'completed']
    if active:
        current = max(active, key=lambda item: item['id'])
        print(f'Waiting for Nightly run {current["id"]}: {current["html_url"]}')
        state = wait_run(repo, current['id'], deadline, args.poll_seconds)
        if state['conclusion'] != 'success':
            raise SystemExit(f'Nightly {state["conclusion"]}: {current["html_url"]}')
        print(f'Nightly succeeded: {current["html_url"]}')
        return
    known = {item['id'] for item in runs}
    run('git', 'push', 'origin', '--delete', branch, check=False)
    git('push', 'origin', f'{args.sha}:refs/heads/{branch}')
    try:
        gh('workflow', 'run', 'nightly.yml', '--repo', repo, '--ref', branch)
        while True:
            runs = workflow_runs(repo, 'nightly.yml', args.sha)
            fresh = [item for item in runs if item['id'] not in known and item['event'] == 'workflow_dispatch']
            if len(fresh) > 1:
                raise SystemExit('several new Nightly runs for the merged commit; refusing to guess')
            if fresh:
                break
            if time.time() >= deadline:
                break
            time.sleep(args.poll_seconds)
        if not fresh:
            raise SystemExit('Nightly was dispatched but no matching run appeared')
        url = fresh[0]['html_url']
        state = wait_run(repo, fresh[0]['id'], deadline, args.poll_seconds)
        if state['conclusion'] != 'success':
            raise SystemExit(f'Nightly {state["conclusion"]}: {url}')
        print(f'Nightly succeeded: {url}')
    finally:
        run('git', 'push', 'origin', '--delete', branch, check=False)


def verify_release(repo, tag):
    data = json.loads(gh('release', 'view', tag, '--repo', repo, '--json', 'isDraft,isPrerelease,assets'))
    if data['isDraft']:
        raise SystemExit(f'release {tag} is still a draft')
    names = {asset['name'] for asset in data['assets']}
    required = release_assets.required_names(tag.lstrip('v'))
    missing = required - names
    if missing:
        raise SystemExit(f'release {tag} is missing required assets: {sorted(missing)}')
    with tempfile.TemporaryDirectory() as folder:
        gh('release', 'download', tag, '--repo', repo, '--pattern', 'SHA256SUMS.txt', '--dir', folder)
        lines = pathlib.Path(folder, 'SHA256SUMS.txt').read_text().splitlines()
    listed = {line.split()[-1] for line in lines if line.strip()}
    uncovered = names - {'SHA256SUMS.txt'} - listed
    if uncovered:
        raise SystemExit(f'SHA256SUMS.txt does not cover {sorted(uncovered)}')
    print(f'Release {tag} is public with {len(names)} assets')


def remote_tag(tag):
    refs = {}
    for line in run('git', 'ls-remote', '--tags', 'origin').stdout.splitlines():
        sha, name = line.split()
        refs[name] = sha
    return refs.get(f'refs/tags/{tag}^{{}}') or refs.get(f'refs/tags/{tag}')


def newest_release_run(repo, sha, tag):
    runs = [item for item in workflow_runs(repo, 'release.yml', sha)
            if item['event'] == 'workflow_dispatch' and item['head_branch'] == tag]
    return max(runs, key=lambda item: item['id']) if runs else None


def ensure_tag(tag, sha):
    existing = remote_tag(tag)
    if existing:
        if existing != sha:
            raise SystemExit(f'{tag} already exists at {existing}, not {sha}')
        print(f'{tag} already points at {sha}')
        return
    local = git('tag', '--list', tag).strip()
    if local and git('rev-parse', f'{tag}^{{commit}}').strip() != sha:
        raise SystemExit(f'{tag} already exists locally at another commit')
    if not local:
        git('-c', 'user.name=mtsarac', '-c', 'user.email=mtsarac03@gmail.com', 'tag', '-a', tag, '-m', tag, sha)
    result = run('git', 'push', 'origin', f'refs/tags/{tag}', check=False)
    if result.returncode and remote_tag(tag) != sha:
        raise SystemExit(f'cannot push {tag}: {(result.stderr or result.stdout).strip()}')


def publish(args):
    repo = repository()
    tag = f'v{args.version}'
    if git('rev-parse', 'HEAD').strip() != args.sha:
        raise SystemExit(f'HEAD is not the merged commit {args.sha}')
    ensure_tag(tag, args.sha)
    deadline = time.time() + args.timeout_minutes * 60
    current = newest_release_run(repo, args.sha, tag)
    if current:
        state = wait_run(repo, current['id'], deadline, args.poll_seconds)
        if state['conclusion'] == 'success':
            verify_release(repo, tag)
            print(f'Release {tag} is done: {current["html_url"]}')
            return
        if state['conclusion'] == 'timeout':
            raise SystemExit(f'Release {current["html_url"]} is still running; resume with: gh workflow run release.yml --ref {tag} -f publish=true')
        print(f'Release run {current["html_url"]} ended {state["conclusion"]}; starting a new one')
    fresh = []
    try:
        known = {item['id'] for item in workflow_runs(repo, 'release.yml', args.sha)}
        gh('workflow', 'run', 'release.yml', '--repo', repo, '--ref', tag, '-f', 'publish=true', '-f', 'agent_version=', '-f', 'published_version_floor=')
        while True:
            runs = workflow_runs(repo, 'release.yml', args.sha)
            fresh = [item for item in runs if item['id'] not in known and item['event'] == 'workflow_dispatch' and item['head_branch'] == tag]
            if len(fresh) > 1:
                raise SystemExit('several new Release runs for the tag; refusing to guess')
            if fresh:
                break
            if time.time() >= deadline:
                break
            time.sleep(args.poll_seconds)
        if not fresh:
            raise SystemExit('Release was dispatched but no matching run appeared')
        url = fresh[0]['html_url']
        state = wait_run(repo, fresh[0]['id'], deadline, args.poll_seconds)
        if state['conclusion'] != 'success':
            raise SystemExit(f'Release {state["conclusion"]}: {url}')
        verify_release(repo, tag)
    except SystemExit:
        where = f' ({fresh[0]["html_url"]})' if fresh else ''
        print(f'tag {tag} is kept{where}; resume with: gh workflow run release.yml --ref {tag} -f publish=true')
        raise


def main(argv=None):
    parser = argparse.ArgumentParser()
    commands = parser.add_subparsers(dest='command', required=True)

    guard_parser = commands.add_parser('guard')
    guard_parser.add_argument('--ref', required=True)
    guard_parser.add_argument('--actor', required=True)
    guard_parser.add_argument('--owner', required=True)

    plan_parser = commands.add_parser('plan')
    plan_parser.add_argument('--sha', required=True)
    plan_parser.add_argument('--bump', choices=['auto', 'patch', 'minor', 'exact'], default='auto')
    plan_parser.add_argument('--next-version', default='')
    plan_parser.add_argument('--date', default='')
    plan_parser.add_argument('--require-main-head', action='store_true')

    commands.add_parser('preflight')

    write_parser = commands.add_parser('write')
    write_parser.add_argument('--sha', required=True)
    write_parser.add_argument('--bump', choices=['auto', 'patch', 'minor', 'exact'], default='auto')
    write_parser.add_argument('--next-version', default='')
    write_parser.add_argument('--expect-version', default='')
    write_parser.add_argument('--date', default=datetime.date.today().isoformat())

    resume_parser = commands.add_parser('resume')
    resume_parser.add_argument('--sha', required=True)

    nightly_parser = commands.add_parser('nightly')
    nightly_parser.add_argument('--sha', required=True)
    nightly_parser.add_argument('--version', required=True)
    nightly_parser.add_argument('--timeout-minutes', type=int, default=100)
    nightly_parser.add_argument('--poll-seconds', type=int, default=30)

    publish_parser = commands.add_parser('publish')
    publish_parser.add_argument('--sha', required=True)
    publish_parser.add_argument('--version', required=True)
    publish_parser.add_argument('--timeout-minutes', type=int, default=90)
    publish_parser.add_argument('--poll-seconds', type=int, default=30)

    args = parser.parse_args(argv)
    handlers = {'guard': guard, 'plan': plan, 'preflight': preflight, 'write': write, 'resume': resume, 'nightly': nightly, 'publish': publish}
    handlers[args.command](args)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
