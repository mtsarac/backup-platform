# 0005: One tenant per UserAdmin

A UserAdmin belongs to exactly one tenant; a tenant may have several UserAdmins. The UI routes a UserAdmin straight to their tenant and has no tenant picker. This narrows 0002, which allowed membership in several tenants; full rights inside the tenant are unchanged. Whether the backend enforces a single membership is checked in the backend audit. See [#521](https://github.com/mtsarac/backup-platform/issues/521).
