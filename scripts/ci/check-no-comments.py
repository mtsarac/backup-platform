#!/usr/bin/env python3
import io
import re
import sys
import tokenize

EXEMPT_HASH = re.compile(
    r'^#\s*(noqa|type:|pragma:|pylint:|mypy:|pyright:|ruff:|fmt:|isort:|nosec|flake8:|shellcheck|requires)(?![A-Za-z0-9_])',
    re.I)
COOKIE = re.compile(r'^#.*coding[:=]')
SEPS = ' \t;|&()<>'


def csharp(text):
    found = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c == '/' and i + 1 < n and text[i + 1] == '/':
            end = text.find('\n', i)
            end = n if end < 0 else end
            found.append((i, text[i:end]))
            i = end
        elif c == '/' and i + 1 < n and text[i + 1] == '*':
            end = text.find('*/', i + 2)
            end = n if end < 0 else end + 2
            found.append((i, text[i:end]))
            i = end
        elif c in '$@' and i + 1 < n and text[i + 1] in '$@"':
            j = i
            verbatim = False
            while j < n and text[j] in '$@':
                verbatim = verbatim or text[j] == '@'
                j += 1
            if j < n and text[j] == '"':
                i = string(text, j, verbatim)
            else:
                i = j
        elif c == '"':
            i = string(text, i, False)
        elif c == "'":
            i = char(text, i)
        elif c == '#' and text[text.rfind('\n', 0, i) + 1:i].strip() == '':
            end = text.find('\n', i)
            i = n if end < 0 else end
        else:
            i += 1
    return found


def string(text, quote, verbatim):
    n = len(text)
    run = 1
    while quote + run < n and text[quote + run] == '"':
        run += 1
    if not verbatim and run >= 3:
        close = '"' * run
        end = text.find(close, quote + run)
        return n if end < 0 else end + run
    i = quote + 1
    while i < n:
        if verbatim and text[i] == '"':
            if i + 1 < n and text[i + 1] == '"':
                i += 2
                continue
            return i + 1
        if not verbatim and text[i] == '\\':
            i += 2
        elif not verbatim and text[i] == '"':
            return i + 1
        else:
            i += 1
    return n


def char(text, quote):
    i = quote + 1
    n = len(text)
    while i < n:
        if text[i] == '\\':
            i += 2
        elif text[i] == "'":
            return i + 1
        else:
            i += 1
    return n


def python(text):
    found = []
    try:
        tokens = list(tokenize.generate_tokens(io.StringIO(text).readline))
    except (tokenize.TokenError, IndentationError, SyntaxError):
        tokens = []
    for token in tokens:
        if token.type != tokenize.COMMENT:
            continue
        row, col = token.start
        comment = token.string
        if row == 1 and comment.startswith('#!'):
            continue
        if row <= 2 and COOKIE.match(comment):
            continue
        if EXEMPT_HASH.match(comment):
            continue
        found.append((sum(len(line) for line in text.splitlines(True)[:row - 1]) + col, comment))
    return found


def shell_scan(line):
    comment = None
    heredocs = []
    i, n = 0, len(line)
    quote = None
    while i < n:
        c = line[i]
        if quote == "'":
            if c == "'":
                quote = None
            i += 1
        elif quote == '"':
            if c == '\\':
                i += 2
            elif c == '"':
                quote = None
                i += 1
            else:
                i += 1
        elif c == '\\':
            i += 2
        elif c == "'":
            quote = "'"
            i += 1
        elif c == '"':
            quote = '"'
            i += 1
        elif c == '#' and (i == 0 or line[i - 1] in SEPS):
            comment = i
            break
        elif line.startswith('<<', i) and not line.startswith('<<<', i):
            j = i + 2
            strip_tabs = False
            if j < n and line[j] == '-':
                strip_tabs = True
                j += 1
            while j < n and line[j] in ' \t':
                j += 1
            if j < n and line[j] in '"\'':
                q = line[j]
                j += 1
                start = j
                while j < n and line[j] != q:
                    j += 1
                delim = line[start:j]
                if j < n:
                    j += 1
            else:
                start = j
                while j < n and line[j] not in SEPS:
                    j += 1
                delim = line[start:j]
            if delim:
                heredocs.append((delim, strip_tabs))
            i = j
        else:
            i += 1
    return comment, heredocs


def shell(text):
    found = []
    pending = []
    offset = 0
    for index, line in enumerate(text.splitlines(True)):
        body = line.rstrip('\r\n')
        if pending:
            delim, strip_tabs = pending[0]
            check = body.lstrip('\t') if strip_tabs else body
            if check == delim:
                pending.pop(0)
            offset += len(line)
            continue
        if index == 0 and body.startswith('#!'):
            offset += len(line)
            continue
        comment, heredocs = shell_scan(body)
        pending = list(heredocs)
        if comment is not None:
            kept = body[comment:]
            if not kept.startswith('# shellcheck'):
                found.append((offset + comment, kept))
        offset += len(line)
    return found


def powershell(text):
    found = []
    i, n = 0, len(text)
    while i < n:
        c = text[i]
        if c == '<' and i + 1 < n and text[i + 1] == '#':
            end = text.find('#>', i + 2)
            end = n if end < 0 else end + 2
            found.append((i, text[i:end]))
            i = end
        elif c == '#':
            line_start = text.rfind('\n', 0, i) + 1
            end = text.find('\n', i)
            end = n if end < 0 else end
            if not (text[line_start:i].strip() == '' and text[i:end].lstrip().lower().startswith('#requires')):
                found.append((i, text[i:end]))
            i = end
        elif c == '@' and i + 1 < n and text[i + 1] in '\'"':
            q = text[i + 1]
            after = i + 2
            while after < n and text[after] in ' \t\r':
                after += 1
            if after < n and text[after] == '\n':
                match = re.compile(r'^' + re.escape(q + '@'), re.M).search(text, after + 1)
                i = n if not match else match.end()
            else:
                i += 2
        elif c == "'":
            i += 1
            while i < n:
                if text[i] == "'":
                    if i + 1 < n and text[i + 1] == "'":
                        i += 2
                        continue
                    i += 1
                    break
                i += 1
        elif c == '"':
            i += 1
            while i < n:
                if text[i] == '`':
                    i += 2
                elif text[i] == '"':
                    i += 1
                    break
                else:
                    i += 1
        elif c == '`':
            i += 2
        else:
            i += 1
    return found


CHECKERS = {'.cs': csharp, '.py': python, '.sh': shell, '.ps1': powershell}
SKIP_DIR = '/Migrations/'


def line_of(text, offset):
    return text.count('\n', 0, offset) + 1


def main():
    paths = sys.argv[1:] or sys.stdin.read().split()
    failures = 0
    for path in paths:
        ext = path.rsplit('.', 1)[-1] if '.' in path else ''
        checker = CHECKERS.get('.' + ext)
        if checker is None:
            continue
        try:
            text = open(path, encoding='utf-8', errors='surrogateescape').read()
        except OSError as error:
            print(f'{path}: cannot read: {error}', file=sys.stderr)
            failures += 1
            continue
        if ext == 'cs' and (SKIP_DIR in path or '<auto-generated' in text):
            continue
        for offset, comment in checker(text):
            if ext == 'cs' and comment.lstrip('/ ').startswith('<auto-generated'):
                continue
            print(f'{path}:{line_of(text, offset)}: {comment.splitlines()[0][:100]}')
            failures += 1
    return 1 if failures else 0


if __name__ == '__main__':
    sys.exit(main())
