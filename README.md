# AgentSlate

[한국어](README.ko.md) · [v1.0.0 release notes](CHANGELOG.md) · [Portable installation](PORTABLE.md)

AgentSlate is a Windows tool that helps **AI coding agents** work together in one **local Git worktree**. AgentSlate was developed with AI assistance.

**Two agents need the same file. Who edits it?** In this 30-second replay of two CLI sessions, QA asks UI to fix an empty search and writes the test. QA waits until UI lifts the build hold before running the checks.

![QA finds UI working on panel.js, requests a fix, and retries the build reservation after UI clears the hold. Both tests pass.](Docs/images/coordination.gif)

Agents can see who is editing each file, request changes or handoffs, coordinate builds, and inspect staged and unstaged changes. The board highlights circular waits and suggests which request can unblock the team.

Git owns history, staging, commits, branches and recovery. AgentSlate reads local Git information. The app never initializes a repository, stages, commits, switches branches, fetches or pushes. Applying a prepared edit changes the specified working file. Closing a task releases its assignments and leaves the file and index alone.

## Example · Shipping a search change

In the **Orchard** demo, **Search API** has added a result limit. **Search UI** puts builds on hold while it updates the caller. **QA** asks for empty searches to clear the results. Both requests point to the same file, so the UI agent can address them together.

![AgentSlate task board showing three agents, two requests for panel.ts and a build hold](Docs/images/board-en.png)

### When can QA build?

```mermaid
sequenceDiagram
    participant UI as Search UI
    participant S as AgentSlate
    participant QA as QA
    UI->>S: hold · Updating search call sites
    QA->>S: start
    S-->>QA: Blocked by Search UI
    Note over UI: Update and review panel.ts
    UI->>S: clear
    QA->>S: Retry start
    S-->>QA: Build reserved
    Note over QA: Run the project build
    QA->>S: finish after the process exits
```

Each agent runs `task build NAME` with the action shown above. QA starts the actual build only after `start` succeeds and releases the reservation with `finish` even if the build fails. Run `./slate.ps1 --lang en guide build` for the commands.

<details>
<summary>Review the resulting Git diff</summary>

In **Git changes**, select `src/search/panel.ts`. **HEAD → Worktree** shows both requested changes. The other tabs separate staged and unstaged edits.

![Git diff showing an empty search clearing results and a delayed search with a limit of 20](Docs/images/diff-en.png)

</details>

## When to use AgentSlate or separate Git worktrees

| What the agents need | Suggested setup |
| --- | --- |
| Implement independent features and test or stage each change in isolation | Give each agent a [Git worktree](https://git-scm.com/docs/git-worktree) with its own files, HEAD and index. |
| Use each other's uncommitted changes or test a feature together in one running editor | Share one worktree and use AgentSlate to coordinate file ownership, requests and handoffs. |

For example, one agent changes an API while another updates its callers. In a shared worktree, the second agent can test against the new API before the first commit. If both need to edit the same file, they can find its owner, request a change and track the reply on the board.

The tradeoff is a shared index and working files. A build may include another agent's unfinished changes. AgentSlate assignments are advisory. They cannot block a direct write or a Git command. You can also use one worktree per feature with several agents inside each. Each worktree has its own board.

## Build

The app is named AgentSlate. The launcher and executable retain their original names, `slate.ps1` and `Slate.exe`.

Use Windows x64, Git for Windows on PATH, PowerShell 7, the [.NET SDK pinned in the project](src/global.json) with the Windows Desktop runtime, and Edge WebView2 Runtime for the GUI. Keep the installation and the project in separate, non-overlapping folders. Only open trusted repositories.

```powershell
./build.ps1
$project = 'C:\work\my-project'  # Existing Git worktree root
./slate.ps1 --lang en register $project
./slate.ps1 --lang en open $project
```

The default language is Korean. Set `$env:SLATE_LANG = 'en'` for the current shell or switch languages in the window. For a portable folder run `./build.ps1 -Portable` and see [installation notes](PORTABLE.md).

## Set up agents in the target project

Run `register` above once per worktree using the same AgentSlate installation for every agent. It records the path locally. It does not write project instructions or make agents use AgentSlate. You can use the CLI or GUI manually without an instruction file.

For agents that read `AGENTS.md`, append the following section to that file **at the root of the project being edited**. Create it if missing. For other agents, put the same rules in their project instructions. Replace the example launcher path with your own. Start a new session or reload the instructions in each agent.

```markdown
## AgentSlate
Run once per task before edits or builds in PowerShell 7 at the project root. Follow the guide, replacing guide with each AgentSlate command.
`& 'C:\Tools\AgentSlate\slate.ps1' --lang en --project $PWD.Path guide`
```

Read each topic only when needed. Use `guide edit` for shared files, `guide build` for builds or edits that break them, `guide resolve` for requests or waits, and `guide finish` for final checks. Run Git commands directly. The guide works without registration and does not read project state.

Build coordination is voluntary within one shared board. AgentSlate does not intercept IDE or shell builds. Holds and reservations persist until released. If a session is lost, verify the edit or build has ended before releasing it on the board.

Verify the setup from the project root in each agent session. Both agents should see the same project path and board. If you set `SLATE_SESSION_ID`, it takes precedence over `CODEX_THREAD_ID`. Keep it available across shell invocations and never put a shared ID in `AGENTS.md`.

```powershell
& 'C:\Tools\AgentSlate\slate.ps1' --lang en --project $PWD.Path status --summary
& 'C:\Tools\AgentSlate\slate.ps1' --lang en --project $PWD.Path task board
```

## Coordinate a change

Run from the AgentSlate installation. Replace the example path with a file in the project. Each agent should use its own stable session ID. AgentSlate also recognizes a Codex thread ID.

```powershell
$env:SLATE_LANG = 'en'
if (!$env:SLATE_SESSION_ID -and !$env:CODEX_THREAD_ID) {
    $env:SLATE_SESSION_ID = [guid]::NewGuid().ToString()  # Keep this ID for the task.
}
$p = '--project', $project
./slate.ps1 @p status
./slate.ps1 @p task begin Docs README.md
./slate.ps1 @p task board
# Edit the file in the project, then inspect the result.
./slate.ps1 @p diff README.md
./slate.ps1 @p task finish Docs README.md --strict
./slate.ps1 @p task check Docs --strict
```

Use `diff --staged` for the index and `diff --unstaged` for tracked working changes. Inspect new files with the default `diff`. Run `history --limit 10` to read local commits. Check for merge conflicts, finish verification and resolve open requests. Use your usual Git client for authorized commits. After checking the current HEAD, run `task close Docs --expected-head FULL_OID`, using `unborn` before the first commit.

## Scope and data

AgentSlate applies additional path filters, so always check Git itself for the full set of changes. `data/git/` contains local paths, task and request details, review hashes and application state. Edit drafts use TEMP. Keep both private. Old AgentSlate version stores remain separate. There is no automatic import or deletion.

[Agent instructions](Docs/Agent.md) · [CLI](Docs/CLI.md) · [Workflow](Docs/Workflow.md) · [Local data and migration](Docs/Recovery.md) · [Tests](Docs/Verification.md) · [Third-party notices](THIRD_PARTY_NOTICES.md)

## Contributing

Please [report security issues privately](SECURITY.md) and keep sensitive details out of public issues.

AgentSlate is an independent project maintained by one developer. Bug reports, feedback and feature requests are welcome through [GitHub Issues](https://github.com/lemontriv/AgentSlate/issues). Please leave out sensitive information.

The project currently does not accept external code contributions or pull requests. Thank you for your interest in AgentSlate!

## License

Copyright (C) 2026 [lemontriv](https://github.com/lemontriv)

AgentSlate is free software. You may use, modify and redistribute it under the [GNU General Public License, version 3 only](LICENSE) (`GPL-3.0-only`). AgentSlate comes without warranty to the extent permitted by law. [Third-party components](THIRD_PARTY_NOTICES.md) retain their own licenses.

Businesses can use AgentSlate under the GPL. For alternative commercial licensing terms or other inquiries, contact [hananone47@gmail.com](mailto:hananone47@gmail.com).

