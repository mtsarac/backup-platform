#!/usr/bin/env python3
import argparse
import datetime
import pathlib
import re
import subprocess

GROUPS = {
    'feat': 'Added',
    'fix': 'Fixed',
    'perf': 'Changed',
    'refactor': 'Changed',
    'security': 'Security',
}
ORDER = ['Added', 'Changed', 'Fixed', 'Security']
SUBJECT = re.compile(r'^(?P<type>[a-z]+)(?:\((?P<scope>[^)]+)\))?!?: (?P<description>.+)$')


def commits(start, end):
    result = subprocess.run(
        ['git', 'log', '--no-merges', '--reverse', '--format=%s', f'{start}..{end}'],
        check=True, capture_output=True, text=True,
    )
    return result.stdout.splitlines()


def entries(start, end):
    grouped = {name: [] for name in ORDER}
    seen = set()
    for subject in commits(start, end):
        match = SUBJECT.match(subject)
        if not match or subject in seen:
            continue
        group = GROUPS.get(match.group('type'))
        if not group:
            continue
        seen.add(subject)
        scope = match.group('scope')
        description = match.group('description')
        grouped[group].append(f'{scope}: {description}' if scope else description)
    return grouped


def render(start, end, version=None, date=None):
    grouped = entries(start, end)
    heading = f'## [{version}] - {date}' if version else '## [Unreleased]'
    lines = [heading]
    for name in ORDER:
        if not grouped[name]:
            continue
        lines += ['', f'### {name}'] + [f'- {entry}' for entry in grouped[name]]
    return '\n'.join(lines) + '\n'


def write(path, section):
    target = pathlib.Path(path)
    text = target.read_text() if target.exists() else '# Changelog\n'
    current = re.compile(r'^## \[Unreleased\].*?(?=^## \[|\Z)', re.M | re.S)
    if current.search(text):
        text = current.sub(section + '\n', text, count=1)
    else:
        following = re.search(r'^## \[', text, re.M)
        if following:
            text = text[:following.start()] + section + '\n' + text[following.start():]
        else:
            text = text.rstrip() + '\n\n' + section
    target.write_text(text)


parser = argparse.ArgumentParser()
parser.add_argument('--from', dest='start', required=True)
parser.add_argument('--to', dest='end', required=True)
parser.add_argument('--version')
parser.add_argument('--date', default=datetime.date.today().isoformat())
parser.add_argument('--write')
args = parser.parse_args()
section = render(args.start, args.end, args.version, args.date)
if args.write:
    write(args.write, section)
print(section, end='')
