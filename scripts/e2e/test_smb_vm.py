import unittest

import smb_access
import smb_vm

LISTING = """
  .                                   D        0  Fri Dec 25 10:00:00 2026
  ..                                  D        0  Fri Dec 25 10:00:00 2026
  tenants                             D        0  Fri Dec 25 10:00:00 2026

\\tenants\\a
  .                                   D        0  Fri Dec 25 10:00:00 2026
  .name.0123.partial                  A  5242880  Fri Dec 25 10:00:01 2026
  artifact with space.bak             A      128  Sat Dec  5 09:00:01 2026

		1234 blocks of size 4096. 1000 blocks available
"""


class ParseListingTests(unittest.TestCase):
    def test_lists_files_with_their_directory_and_size_and_skips_directories(self):
        self.assertEqual({"tenants/a/.name.0123.partial": 5242880, "tenants/a/artifact with space.bak": 128},
                         smb_vm.parse_listing(LISTING))


class RefusalReasonsTests(unittest.TestCase):
    def test_reads_only_the_refusals_of_the_asked_operation(self):
        entries = [{"action": "agent.access_grant_issued", "details": {"operationId": "a"}},
                   {"action": "agent.access_grant_refused", "details": {"operationId": "a", "reason": "Expiry"}},
                   {"action": "agent.access_grant_refused", "details": {"operationId": "b", "reason": "LeaseConflict"}}]
        self.assertEqual(["Expiry"], smb_access.refusal_reasons(entries, "a"))


if __name__ == "__main__":
    unittest.main()
