# Manual acceptance: SQL Server backup chains

This flow is run by hand in a browser and is not part of CI. It checks plan creation and editing, typed history, range and zone selection, re-confirmation after a changed plan, and the restore result with its part list. Screenshots stay under `/tmp/bp-912/` and are never committed or uploaded.

## Stack

- API, PostgreSQL and web app from `docker-compose.yml` in an own compose project and network.
- One linux-x64 agent enrolled from the Computers page. Use its own credential and staging directories.
- One SQL Server container with a database in the FULL recovery model. On the agent set `Agent__Backup__Staging__Mapping=Mapped`, `Agent__Backup__Staging__ServerDirectory` (the path inside the container) and `Agent__Backup__Staging__AgentDirectory` (the same folder on the host).
- A table that gets one row with its UTC time every 20 seconds, so a restored moment can be counted.
- Chromium at 1440x900, Turkish, light. Repeat the main screens in English and dark.

SQL Server on a port other than 1433: the new-job wizard has no port field, so save with the host only and set the port under job settings, Source.

## Flow

| # | Step | Expected |
|---|------|----------|
| 1 | Create a job with full, differential and transaction log backups. | The wizard requires an enabled full backup, asks to turn copy-only off, and shows the recovery model notice, with a warning for a SIMPLE database. |
| 2 | Change the log schedule to every 5 minutes with 1 minute grace. Save and reopen. | The saved values and the next run time of each type are shown. A type that is switched off keeps its cron, zone and grace. |
| 3 | Start the full backup, then a differential and a log backup from the Chain tab. | All three succeed. The chain card shows the base full backup, the restorable window and the member counts. |
| 4 | Stop the agent across a log time, then start it. | History shows that the log backup did not start on time, apart from runs. |
| 5 | Open History and one run of each type. | Type, time in the schedule zone and chain are shown. |
| 6 | Restore a second between two log backups into a new database. | The confirmation shows the second, the zone of the full schedule and the backups to be used. The restored table holds exactly the rows up to that second. |
| 7 | Choose the latest state explicitly, go to the confirmation, wait for the next log backup, then start. | The latest state is not preselected. A new confirmation is asked and names the new log backup. The restored table holds the rows up to the new time. |
| 8 | Open the restore result and its parts. | The restored moment, the outcome and each applied part with its type are shown with correct times. |
| 9 | Run `BACKUP LOG` outside the platform, wait for the next log backup. | The job and the chain card say the chain is broken and that a new full backup is needed. |
| 10 | Take a new full backup and choose a second between the two chains. | The second is refused with the nearest ranges before and after. |
| 11 | Open a month without restore points. | The calendar says there are none and no earlier selection can be confirmed. |
| 12 | Replace an existing database and type the wrong name. | The restore cannot be started. |
| 13 | Use an existing database name for a new database. | The check says the name already exists. |
| 14 | Stop the agent during the check, and again during a restore. | Both end with a lost-connection result that names what to check in the target database. |
| 15 | Reload the page in every wizard step, on job settings and on the restore result. | Nothing is started or changed by a reload, and input is not lost without a warning. |

Step 11 needs restore points in two months that are not adjacent. On a disposable stack this can be made by moving `BackupFinishedAt`, `LastValidRestoreTime` and `CreatedAt` of the older chain back two months in `backup_artifacts`.

## Check restored rows

```sql
SELECT COUNT(*), MAX(Zaman) FROM <restored>.dbo.Olay;
SELECT COUNT(*) FROM <source>.dbo.Olay WHERE Zaman <= '<chosen moment in UTC>';
```

Both counts must match.
