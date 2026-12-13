# 0004: One design language enforced by shared patterns

The frontend uses the stock shadcn neutral look (Base UI variant) as its only design language, described in DESIGN.md. Feature code composes shared patterns (DataTable, PageHeader, form fields, StatusBadge, ConfirmDialog, EmptyState) and never defines its own table, card or base control; a lint rule enforces this. Color is used only for status. Several earlier UI reworks drifted because each page styled itself, so we trade per-page freedom for consistency. Earlier redesign documents are retired.
