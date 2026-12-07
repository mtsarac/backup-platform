# 0008: Backend audit rule: one boundary per ticket, every finding proven by a failing test

A review ticket covers one trust boundary or one risky backend area. Each finding is commented on the ticket, proven by a failing test, and then fixed. A finding too big for the ticket's pull request becomes a linked bug issue instead of widening the review. Every finding is fixed before the next release. See [#560](https://github.com/mtsarac/backup-platform/issues/560).
