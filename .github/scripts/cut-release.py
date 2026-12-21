#!/usr/bin/env python3
import argparse
import datetime
import importlib.util
import json
import os
import pathlib
import subprocess
import tempfile
import time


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


def write(args):
    module = changelog()
    git('fetch', 'origin', 'main')
    head = git('rev-parse', 'origin/main').strip()
    if head != args.sha:
        raise SystemExit(f'main is at {head}, not {args.sha}; press again on the current main HEAD')
    if git('rev-parse', 'HEAD').strip() != args.sha:
        git('checkout', '--detach', args.sha)
    previous = module.previous_tag(args.sha)
    grouped, maintenance, best = module.collect(previous or '', args.sha)
    version, _ = module.plan_version(previous, args.bump, best, args.next_version)
    if args.expect_version and version != args.expect_version:
        raise SystemExit(f'planned {args.expect_version} but the range now gives {version}; press again')
    changed = module.write_section('CHANGELOG.md', version, args.date, grouped, maintenance)
    if changed:
        names = git('diff', '--name-only').split()
        if names != ['CHANGELOG.md']:
            raise SystemExit(f'the release write touched {names}, expected only CHANGELOG.md')
        git('add', 'CHANGELOG.md')
        git('-c', 'user.name=mtsarac', '-c', 'user.email=mtsarac03@gmail.com', 'commit', '-m', f'chore(release): v{version}')
        run('git', 'push', 'origin', 'HEAD:main')
    else:
        print('CHANGELOG already contains this section')
    merged = git('rev-parse', 'HEAD').strip()
    output('merged-sha', merged)
    output('changed', 'true' if changed else 'false')
    print(f'merged-sha: {merged}')


def nightly(args):
    repo = repository()
    deadline = time.time() + args.timeout_minutes * 60
    runs = workflow_runs(repo, 'nightly.yml', args.sha)
    success = [item for item in runs if item['status'] == 'completed' and item['conclusion'] == 'success']
    if success:
        print(f'Reusing Nightly run {success[0]["id"]}: {success[0]["html_url"]}')
        return
    known = {item['id'] for item in runs}
    gh('workflow', 'run', 'nightly.yml', '--repo', repo, '--ref', 'main')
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


def verify_release(repo, tag):
    data = json.loads(gh('release', 'view', tag, '--repo', repo, '--json', 'isDraft,isPrerelease,assets'))
    if data['isDraft']:
        raise SystemExit(f'release {tag} is still a draft')
    names = {asset['name'] for asset in data['assets']}
    if 'SHA256SUMS.txt' not in names or len(names) < 2:
        raise SystemExit(f'release {tag} is missing its assets or SHA256SUMS.txt')
    with tempfile.TemporaryDirectory() as folder:
        gh('release', 'download', tag, '--repo', repo, '--pattern', 'SHA256SUMS.txt', '--dir', folder)
        lines = pathlib.Path(folder, 'SHA256SUMS.txt').read_text().splitlines()
    listed = {line.split()[-1] for line in lines if line.strip()}
    missing = names - {'SHA256SUMS.txt'} - listed
    if missing:
        raise SystemExit(f'SHA256SUMS.txt does not cover {sorted(missing)}')
    print(f'Release {tag} is public with {len(names)} assets')


def publish(args):
    repo = repository()
    tag = f'v{args.version}'
    if git('tag', '--list', tag).strip():
        raise SystemExit(f'{tag} already exists locally')
    if run('git', 'ls-remote', '--tags', 'origin', f'refs/tags/{tag}', check=False).stdout.strip():
        raise SystemExit(f'{tag} already exists on the remote')
    if git('rev-parse', 'HEAD').strip() != args.sha:
        raise SystemExit(f'HEAD is not the merged commit {args.sha}')
    deadline = time.time() + args.timeout_minutes * 60
    fresh = []
    git('-c', 'user.name=mtsarac', '-c', 'user.email=mtsarac03@gmail.com', 'tag', '-a', tag, '-m', tag, args.sha)
    run('git', 'push', 'origin', f'refs/tags/{tag}')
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

    nightly_parser = commands.add_parser('nightly')
    nightly_parser.add_argument('--sha', required=True)
    nightly_parser.add_argument('--timeout-minutes', type=int, default=100)
    nightly_parser.add_argument('--poll-seconds', type=int, default=30)

    publish_parser = commands.add_parser('publish')
    publish_parser.add_argument('--sha', required=True)
    publish_parser.add_argument('--version', required=True)
    publish_parser.add_argument('--timeout-minutes', type=int, default=90)
    publish_parser.add_argument('--poll-seconds', type=int, default=30)

    args = parser.parse_args(argv)
    handlers = {'guard': guard, 'plan': plan, 'preflight': preflight, 'write': write, 'nightly': nightly, 'publish': publish}
    handlers[args.command](args)
    return 0


if __name__ == '__main__':
    raise SystemExit(main())
