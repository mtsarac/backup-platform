# Retention retires a group, then cleans up storage

Retention marks everything older than the cut of a job for deletion at one instant, with one deletion time. Those backups stop being restorable when that time passes, and only then is storage cleaned up, one copy at a time and retried until it works. The order of the physical deletions therefore does not matter, and a failed cleanup never brings part of a group back.

Marking runs in pieces so that the tenant retention lock is held only briefly. Each piece decides again, takes the newest backups first and stops at the first one it cannot lock. A run that stops half way leaves a complete older chain, never a log or differential without its base.

Pruning dependents before their base while both stay restorable was not chosen: every step would have to prove the promised restore window again.
