# Lab scenario: <scenario name>

- Commit: <7 to 40 lowercase hex characters>
- Date: <YYYY-MM-DD>
- Environment: <hosts, operating systems, product versions, stack address>
- Inputs: <source database or files, target share or pool, agent build, credentials by reference only>
- Lab constraints: VMs are shut down after the run and never snapshotted.

## Criteria

| ID | Criterion |
|----|-----------|
| C1 | <what must hold> |
| C2 | <what must hold> |

## Results

| ID | Result | Evidence |
|----|--------|----------|
| C1 | PASS | <short sanitized observation> |
| C2 | BLOCKED | <reason the run could not execute> |

Valid results are PASS, FAIL and BLOCKED. Every criterion appears exactly once under Results, and a FAIL or BLOCKED row states a reason. Do not put secrets, tokens, artifact hashes or personal paths in the record; raw logs and hashes stay local.

Validate a record before committing it:

```bash
python3 scripts/e2e/lab_record.py validate docs/e2e/results/<record>.md
```
