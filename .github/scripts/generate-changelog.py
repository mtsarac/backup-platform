#!/usr/bin/env python3
import argparse
import datetime
import pathlib
import re
import subprocess
import sys

GROUPS = {
    'feat': 'Added',
    'fix': 'Fixed',
    'perf': 'Changed',
    'refactor': 'Changed',
    'security': 'Security',
}
ORDER = ['Added', 'Changed', 'Fixed', 'Security']
PATCH_TYPES = {'fix', 'perf', 'refactor', 'security'}
MAINTENANCE_TYPES = {'chore', 'ci', 'docs', 'test', 'style', 'build', 'wip'}
NOISE_SCOPES = {'ci', 'e2e', 'test', 'i18n', 'docs', 'build', 'chore', 'deps'}
NOISE_SUBJECT = re.compile(r'\b(review|rebase|fixup)\b', re.I)
BOOKKEEPING_SUBJECT = re.compile(r'\b(label|labels|catalog|regenerate)\b', re.I)
SUBJECT = re.compile(r'^(?P<type>[a-z]+)(?:\((?P<scope>[^)]+)\))?(?P<bang>!)?: (?P<description>.+)$')
TAG = re.compile(r'^v0\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')
EXACT = re.compile(r'^0\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$')
FOOTER = re.compile(r'^BREAKING[ -]CHANGE:', re.M)
TICKET = re.compile(r'\(#(\d+)\)')
SECTION = re.compile(r'^## \[(?P<version>[^\]]+)\](?: - (?P<date>[^\n]+))?[ \t]*$', re.M)
GROUP_HEADING = re.compile(r'^### (?P<name>[A-Za-z]+)[ \t]*$', re.M)
EM_DASH = '\u2014'


def git(*args):
    result = subprocess.run(['git', *args], capture_output=True, text=True)
    if result.returncode:
        raise SystemExit(f'git {" ".join(args)} failed: {result.stderr.strip()}')
    return result.stdout


def numbers(version):
    return tuple(int(part) for part in version.split('.'))


def previous_tag(rev):
    tags = [tag for tag in git('tag', '--merged', rev).splitlines() if TAG.fullmatch(tag)]
    return max(tags, key=lambda tag: numbers(tag[1:])) if tags else None


def commit_records(start, end):
    revision = f'{start}..{end}' if start else end
    raw = git('log', '--no-merges', '--reverse', '--format=%s%x00%B%x00%x1e', revision)
    for chunk in raw.split('\x1e'):
        chunk = chunk.strip('\n')
        if not chunk:
            continue
        parts = chunk.split('\x00')
        yield parts[0], parts[1]


def parse(subject, body):
    match = SUBJECT.match(subject)
    breaking = bool(FOOTER.search(body)) or bool(match and match.group('bang'))
    if not match:
        return {'type': None, 'scope': None, 'description': subject, 'breaking': breaking, 'subject': subject}
    return {
        'type': match.group('type'),
        'scope': match.group('scope'),
        'description': match.group('description'),
        'breaking': breaking,
        'subject': subject,
    }


def dependency(change):
    scope = (change['scope'] or '').lower()
    subject = change['subject'].lower()
    return scope == 'deps' or scope.startswith('deps-') or subject.startswith('bump ') or 'dependabot' in subject


def strength(change):
    if change['breaking']:
        return 3
    if dependency(change):
        return 0
    if change['type'] == 'feat':
        return 2
    if change['type'] in PATCH_TYPES:
        return 1
    return 0


def entry(change):
    text = f"{change['scope']}: {change['description']}" if change['scope'] else change['description']
    text = text.replace(EM_DASH, '-')
    return f'**breaking:** {text}' if change['breaking'] else text


def is_maintenance(change):
    scope = (change['scope'] or '').lower()
    if scope in NOISE_SCOPES or NOISE_SUBJECT.search(change['description']):
        return True
    return change['type'] == 'fix' and bool(BOOKKEEPING_SUBJECT.search(change['description']))


def collect(start, end):
    grouped = {name: [] for name in ORDER}
    seen = set()
    tickets = set()
    maintenance = set()
    best = 0
    for subject, body in commit_records(start, end):
        if subject in seen:
            continue
        seen.add(subject)
        change = parse(subject, body)
        best = max(best, strength(change))
        ticket = TICKET.search(subject)
        if change['breaking']:
            grouped[GROUPS.get(change['type'], 'Changed')].append(entry(change))
        elif dependency(change) or change['type'] in MAINTENANCE_TYPES or is_maintenance(change):
            maintenance.add(ticket.group(1) if ticket else subject)
        elif change['type'] in GROUPS:
            group = GROUPS[change['type']]
            if ticket:
                if (group, ticket.group(1)) in tickets:
                    continue
                tickets.add((group, ticket.group(1)))
            grouped[group].append(entry(change))
    return grouped, len(maintenance), best


def exact_version(previous, exact):
    if not exact:
        raise SystemExit('exact requires --next-version 0.minor.patch')
    if not EXACT.fullmatch(exact):
        raise SystemExit(f'invalid exact version {exact!r}: expected 0.minor.patch without a prerelease suffix')
    if numbers(exact) <= numbers(previous[1:] if previous else '0.0.0'):
        raise SystemExit(f'exact version {exact} must be greater than {previous or "0.0.0"}')
    tag = f'v{exact}'
    if git('tag', '--list', tag).strip():
        raise SystemExit(f'tag {tag} already exists locally')
    remote = subprocess.run(['git', 'ls-remote', '--tags', 'origin', f'refs/tags/{tag}'], capture_output=True, text=True)
    if remote.returncode:
        raise SystemExit(f'cannot check remote tags: {remote.stderr.strip()}')
    if remote.stdout.strip():
        raise SystemExit(f'tag {tag} already exists on the remote')
    return exact


def plan_version(previous, bump, best, exact=None):
    if bump == 'exact':
        return exact_version(previous, exact), f'exact {exact}'
    if bump == 'auto':
        if best == 0:
            raise SystemExit('nothing to release')
        bump = 'minor' if best >= 2 else 'patch'
        reason = 'breaking change' if best == 3 else 'feature' if best == 2 else 'fix'
    else:
        reason = f'forced {bump}'
    if previous is None:
        return '0.1.0', f'{reason} (first release)'
    _, minor, patch = numbers(previous[1:])
    if bump == 'minor':
        return f'0.{minor + 1}.0', reason
    return f'0.{minor}.{patch + 1}', reason


def render(grouped, maintenance, version=None, date=None):
    has_entries = any(grouped[name] for name in ORDER)
    lines = [f'## [{version}] - {date}' if version else '## [Unreleased]']
    for name in ORDER:
        entries = list(grouped[name])
        if name == 'Changed' and maintenance and has_entries:
            entries.append(f'Maintenance: {maintenance} updates')
        if not entries:
            continue
        lines += ['', f'### {name}'] + [f'- {item}' for item in entries]
    return '\n'.join(lines) + '\n'


def sections(text):
    matches = list(SECTION.finditer(text))
    result = []
    for index, match in enumerate(matches):
        end = matches[index + 1].start() if index + 1 < len(matches) else len(text)
        result.append({'version': match.group('version'), 'start': match.start(), 'end': end, 'body_start': match.end()})
    return result


def curated_entries(text):
    result = []
    for section in sections(text):
        if section['version'] != 'Unreleased':
            continue
        group = 'Changed'
        for raw in text[section['body_start']:section['end']].splitlines():
            heading = GROUP_HEADING.match(raw)
            if heading:
                group = heading.group('name') if heading.group('name') in ORDER else 'Changed'
            elif raw.startswith('- '):
                result.append((group, raw[2:].replace(EM_DASH, '-')))
    return result


def extract(text, version):
    for section in sections(text):
        if section['version'] == version:
            return text[section['start']:section['end']].strip('\n') + '\n'
    return None


def body_groups(body):
    groups = {}
    group = None
    for raw in body.splitlines():
        heading = GROUP_HEADING.match(raw)
        if heading:
            group = heading.group('name')
            groups.setdefault(group, [])
        elif group and raw.startswith('- '):
            groups[group].append(raw[2:])
    return groups


def covers(old, new):
    old_groups = body_groups(old)
    for group, items in body_groups(new).items():
        if not set(items) <= set(old_groups.get(group, [])):
            return False
    return True


def merge_curated(text, grouped):
    merged = {name: [] for name in ORDER}
    seen = set()
    for group, item in curated_entries(text):
        if item not in seen:
            merged[group].append(item)
            seen.add(item)
    for name in ORDER:
        for item in grouped[name]:
            if item not in seen:
                merged[name].append(item)
                seen.add(item)
    return merged


def planned_section(text, version, date, grouped, maintenance):
    return render(merge_curated(text, grouped), maintenance, version, date)


def write_section(path, version, date, grouped, maintenance):
    target = pathlib.Path(path)
    text = target.read_text() if target.exists() else '# Changelog\n'
    if git('tag', '--list', f'v{version}').strip():
        raise SystemExit(f'v{version} is already tagged')
    section = planned_section(text, version, date, grouped, maintenance)
    matches = [item for item in sections(text) if item['version'] == version]
    if matches:
        for extra in reversed(matches[1:]):
            text = text[:extra['start']] + text[extra['end']:]
        target_section = next(item for item in sections(text) if item['version'] == version)
        old_body = text[target_section['body_start']:target_section['end']].strip('\n')
        new_body = section.split('\n', 1)[1].strip('\n') if '\n' in section else ''
        if old_body == new_body or covers(old_body, new_body):
            return False
        text = text[:target_section['start']] + section + text[target_section['end']:]
        target.write_text(text)
        return True
    unreleased = next((item for item in sections(text) if item['version'] == 'Unreleased'), None)
    if unreleased:
        rest = text[unreleased['end']:]
        text = text[:unreleased['start']] + '## [Unreleased]\n\n' + section
        if rest.strip():
            text += '\n' + rest.lstrip('\n')
    else:
        following = SECTION.search(text)
        if following:
            text = text[:following.start()] + section + '\n' + text[following.start():]
        else:
            text = text.rstrip() + '\n\n' + section
    target.write_text(text)
    return True


def main(argv=None):
    parser = argparse.ArgumentParser()
    parser.add_argument('--from', dest='start')
    parser.add_argument('--to', dest='end')
    parser.add_argument('--version')
    parser.add_argument('--bump', choices=['auto', 'patch', 'minor', 'exact'])
    parser.add_argument('--next-version')
    parser.add_argument('--date', default=datetime.date.today().isoformat())
    parser.add_argument('--write')
    parser.add_argument('--extract', metavar='VERSION')
    parser.add_argument('--file', default='CHANGELOG.md')
    args = parser.parse_args(argv)
    if args.extract:
        found = extract(pathlib.Path(args.file).read_text(), args.extract)
        if found is None:
            raise SystemExit(f'no CHANGELOG section for {args.extract}')
        print(found, end='')
        return 0
    if not args.end:
        parser.error('--to is required')
    if args.bump:
        previous = previous_tag(args.end)
        grouped, maintenance, best = collect(previous or '', args.end)
        version, reason = plan_version(previous, args.bump, best, args.next_version)
        if args.version and args.version != version:
            raise SystemExit(f'planned version {args.version} but the range now gives {version}')
        print(f'previous-tag: {previous or "none"}', file=sys.stderr)
        print(f'version: {version}', file=sys.stderr)
        print(f'reason: {reason}', file=sys.stderr)
    else:
        grouped, maintenance, _ = collect(args.start or '', args.end)
        version = args.version
    if args.write:
        if not version:
            raise SystemExit('--write requires a version')
        changed = write_section(args.write, version, args.date, grouped, maintenance)
        print('written' if changed else 'unchanged')
        return 0
    if version:
        path = pathlib.Path(args.file)
        text = path.read_text() if path.exists() else ''
        print(planned_section(text, version, args.date, grouped, maintenance), end='')
    else:
        print(render(grouped, maintenance), end='')
    return 0


if __name__ == '__main__':
    sys.exit(main())
