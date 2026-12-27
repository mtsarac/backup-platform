#!/usr/bin/env python3
import os
import subprocess
import tempfile
import unittest
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
SCRIPT = REPO / 'scripts/integration/run-upgrade-from-release.sh'


class Detect(unittest.TestCase):
    def detect(self, paths=None, force=False, pinned=True, **environment):
        arguments = [str(SCRIPT), '--detect']
        if force:
            arguments.append('--force')
        path = pin = None
        if pinned:
            with tempfile.NamedTemporaryFile('w', prefix='bp-upgrade-pin-', delete=False) as handle:
                handle.write('PREVIOUS_RELEASE_VERSION=0.4.1\nPREVIOUS_RELEASE_COMMIT=25da5d0979fcaa572ad7b5d0f1fcbf45635b952d\n')
                pin = handle.name
            environment['PIN_FILE'] = pin
        if paths is not None:
            with tempfile.NamedTemporaryFile('w', prefix='bp-upgrade-paths-', delete=False) as handle:
                handle.write('\n'.join(paths) + '\n')
                path = handle.name
            arguments += ['--changed-paths', path]
        try:
            return subprocess.run(
                arguments,
                env={**os.environ, 'GITHUB_OUTPUT': '', **environment},
                capture_output=True, text=True, timeout=30, check=False)
        finally:
            if path:
                os.unlink(path)
            if pin:
                os.unlink(pin)

    def assert_run(self, expected, paths, force=False, pinned=True, **environment):
        result = self.detect(paths, force=force, pinned=pinned, **environment)
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(result.stdout.strip(), f'run={str(expected).lower()}', result.stderr)

    def test_paused_pin_skips_with_one_line(self):
        result = self.detect(pinned=False)
        self.assertEqual(result.returncode, 0, result.stderr)
        lines = result.stdout.strip().splitlines()
        self.assertEqual(lines[-1], 'run=false')
        self.assertEqual(len([l for l in lines if 'no supported previous release' in l]), 1)

    def test_paused_pin_forced_run_skips_with_one_line(self):
        result = self.detect(force=True, pinned=False)
        self.assertEqual(result.returncode, 0, result.stderr)
        lines = result.stdout.strip().splitlines()
        self.assertEqual(lines[-1], 'run=false')
        self.assertEqual(len([l for l in lines if 'no supported previous release' in l]), 1)

    def test_unrelated_changes_skip(self):
        self.assert_run(False, ['backup-frontend/src/routes/index.tsx', 'README.md', 'e2e/run-browsers.sh'])

    def test_persistence_changes_run(self):
        for path in (
            'backup-backend/src/core/infrastructure/Persistence/PlatformDbContext.cs',
            'backup-backend/src/core/infrastructure/Persistence/Migrations/20261226062204_Baseline.cs',
            'backup-backend/src/core/infrastructure/Scheduling/Schema/quartz-4.7.sql',
            'backup-backend/src/core/infrastructure/Persistence/Schema/baseline-objects.sql',
            'backup-backend/src/core/domain/Backups/BackupRun.cs',
            'backup-backend/src/hosts/api/Program.cs',
            'backup-backend/src/modules/agents/Agents.csproj',
            'backup-backend/Directory.Packages.props',
            'backup-backend/src/core/infrastructure/packages.lock.json',
            'backup-backend/docker-entrypoint.sh',
            'scripts/integration/previous-release.env',
            'scripts/integration/upgrade-fixture.sql',
            'scripts/integration/run-upgrade-from-release.sh',
            '.github/workflows/ci.yml',
        ):
            with self.subTest(path=path):
                self.assert_run(True, [path])

    def test_scheduled_run_always_runs(self):
        self.assert_run(True, None, EVENT_NAME='schedule')

    def test_manual_run_only_on_main(self):
        self.assert_run(True, None, EVENT_NAME='workflow_dispatch', REF='refs/heads/main')
        self.assert_run(False, None, EVENT_NAME='workflow_dispatch', REF='refs/tags/v0.4.2')

    def test_push_and_unknown_events_skip(self):
        self.assert_run(False, None, EVENT_NAME='push')
        self.assert_run(False, None, EVENT_NAME='workflow_call')

    def test_forced_run_ignores_the_ref(self):
        self.assert_run(True, None, force=True, EVENT_NAME='workflow_dispatch', REF='refs/heads/release-nightly/v0.5.0')
        self.assert_run(True, None, force=True, EVENT_NAME='push')

    def test_pull_request_without_base_fails(self):
        result = self.detect(None, EVENT_NAME='pull_request')
        self.assertNotEqual(result.returncode, 0)
        self.assertIn('base and head', result.stderr)

    def test_unknown_option_fails(self):
        result = subprocess.run([str(SCRIPT), '--nope'], capture_output=True, text=True, timeout=30, check=False)
        self.assertEqual(result.returncode, 2)


class Pin(unittest.TestCase):
    def test_pin_is_paused_until_v0_5_is_published(self):
        values = {}
        for line in (REPO / 'scripts/integration/previous-release.env').read_text(encoding='utf-8').splitlines():
            if line and not line.startswith('#'):
                key, _, value = line.partition('=')
                values[key] = value
        self.assertEqual(values['PREVIOUS_RELEASE_VERSION'], '')
        self.assertEqual(values['PREVIOUS_RELEASE_COMMIT'], '')

    def test_one_pin_file_is_referenced_by_the_workflow_and_the_script(self):
        workflow = (REPO / '.github/workflows/ci.yml').read_text(encoding='utf-8')
        self.assertIn('run-upgrade-from-release.sh', workflow)
        self.assertIn('previous-release.env', SCRIPT.read_text(encoding='utf-8'))


if __name__ == '__main__':
    unittest.main()
