#!/usr/bin/env python3
"""Contract test for the dev bootstrap user creation against the current two-role platform API."""
import importlib.util
import json
import tempfile
import unittest
from pathlib import Path

HERE = Path(__file__).parent
spec = importlib.util.spec_from_file_location('bootstrap', HERE / 'bootstrap.py')
bootstrap = importlib.util.module_from_spec(spec)
spec.loader.exec_module(bootstrap)


class FakePlatform:
    def __init__(self, create_status=201):
        self.calls = []
        self.create_status = create_status

    def call(self, method, path, payload=None, expect=None):
        self.calls.append((method, path, payload))
        if method == 'POST' and path == '/api/platform/users':
            return self.create_status, {'userId': 'user-1'}
        if method == 'GET' and path.startswith('/api/platform/users?'):
            return 200, {'items': [{'userId': 'user-1', 'username': 'dev.owner'}]}
        raise AssertionError(f'unexpected platform call {method} {path}')


class FakeSession:
    def __init__(self, password_change_required=True):
        self.password_change_required = password_change_required
        self.calls = []

    def call(self, method, path, payload=None, headers=None, expect=None):
        self.calls.append((method, path, payload))
        if path == '/api/auth/login':
            return 200, {'passwordChangeRequired': self.password_change_required}
        if path == '/api/auth/change-password':
            return 200, {}
        raise AssertionError(f'unexpected session call {method} {path}')


class TenantAdminBootstrapTest(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.accounts_file = str(Path(self.directory.name) / 'accounts.yaml')
        Path(self.accounts_file).write_text('tenant_owner_login: dev.owner\ntenant_owner_password: Initial-Passw0rd!\n')
        Path(self.accounts_file).chmod(0o600)
        self.options = type('Options', (), {'server': 'https://localhost:7179', 'certificate': 'cert.pem',
                                            'accounts_file': self.accounts_file})()

    def tearDown(self):
        self.directory.cleanup()

    def test_creates_tenant_admin_with_current_contract(self):
        platform, session = FakePlatform(), FakeSession(password_change_required=False)
        bootstrap.ensure_tenant_admin(platform, session, self.options, 'tenant-1', 'tenant_owner', 'Local Owner')
        method, path, payload = platform.calls[0]
        self.assertEqual((method, path), ('POST', '/api/platform/users'))
        self.assertEqual(payload['username'], 'dev.owner')
        self.assertEqual(payload['role'], 'UserAdmin')
        self.assertEqual(payload['tenantIds'], ['tenant-1'])
        self.assertNotIn('loginIdentifier', payload)
        self.assertFalse([call for call in platform.calls if 'memberships' in call[1]])

    def test_existing_user_is_seeded_without_membership_route(self):
        platform, session = FakePlatform(create_status=409), FakeSession(password_change_required=False)
        bootstrap.ensure_tenant_admin(platform, session, self.options, 'tenant-1', 'tenant_owner', 'Local Owner')
        self.assertEqual(platform.calls[0][0], 'POST')
        self.assertTrue(any(call[0] == 'GET' and 'search=dev.owner' in call[1] for call in platform.calls))

    def test_first_login_password_change_is_persisted(self):
        platform, session = FakePlatform(), FakeSession(password_change_required=True)
        bootstrap.ensure_tenant_admin(platform, session, self.options, 'tenant-1', 'tenant_owner', 'Local Owner')
        change = next(call for call in session.calls if call[1] == '/api/auth/change-password')
        self.assertEqual(change[2]['currentPassword'], 'Initial-Passw0rd!')
        self.assertEqual(change[2]['newPassword'], 'Initial-Passw0rd!z9')
        self.assertEqual(bootstrap.read_accounts(self.accounts_file)['tenant_owner_password'], 'Initial-Passw0rd!z9')


if __name__ == '__main__':
    unittest.main()
