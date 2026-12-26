COMPONENTS = (
    ('agent-win-x64', 'zip'),
    ('agent-linux-x64', 'tar.gz'),
    ('agent-linux-arm64', 'tar.gz'),
    ('agent-update-linux-x64', 'tar.gz'),
    ('agent-update-linux-arm64', 'tar.gz'),
    ('agent-update-win-x64', 'zip'),
    ('backend-linux-x64', 'tar.gz'),
    ('frontend', 'tar.gz'),
)
UPDATES = (
    ('agent-update-linux-x64', 'tar.gz', False, 'linux-x64', 62),
    ('agent-update-linux-arm64', 'tar.gz', False, 'linux-arm64', 183),
    ('agent-update-win-x64', 'zip', True, 'win-x64', 0x8664),
)


def required_names(version):
    return {f'backup-{component}-{version}.{extension}' for component, extension in COMPONENTS} | {'SHA256SUMS.txt'}


def update_name(component, extension, version):
    return f'backup-{component}-{version}.{extension}'
