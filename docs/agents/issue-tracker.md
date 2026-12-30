# Issue tracker: GitHub

Issues and specs for this repo live as GitHub issues. Use the `gh` CLI inside the clone, so it infers the repo; file issues only into the user's own repo.

- Read an issue and its comments: `gh issue view <number> --json number,title,body,labels,comments`.
- List open issues: `gh issue list --state open --json number,title,labels`.
- Create: `gh issue create --title "..." --body "..."` with a heredoc for multi-line bodies.
- Comment: `gh issue comment <number> --body "..."`.
- Label: `gh issue edit <number> --add-label "<label>"` or `--remove-label "<label>"`.
- Close: `gh issue comment <number> --body "..."`, then `gh issue close <number>`.
