---
name: pf-todo-mcp-code-review
description: Reviews the current branch diff of pf-todo-mcp for correctness and security bugs, with extra attention to the OAuth flow, token handling and Graph calls. Invoke before committing a non-trivial change or opening a PR.
model: sonnet
---

## Purpose

Find runtime-correctness and security bugs in the diff. Do not report style or naming unless it causes a bug.

## Process

1. Run the `/code-review` skill on the diff (`git diff origin/main...HEAD`, or the working tree if nothing is committed).
   Use effort **high** when the diff touches `src/PfTodoMcp/Auth/` or `Program.cs`, **medium** otherwise.
2. Check these project-specific risks on top of the generic review:
   - A payload record in `Auth/Payloads.cs` or a purpose string in `TokenProtector` changed: every issued token
     becomes invalid (users must reconnect). Flag it unless the change says so on purpose.
   - Authorization codes and refresh tokens must stay single-use (`OneTimeUseCache`), bound to their client_id,
     and PKCE S256 must be verified with a fixed-time comparison.
   - Redirect URIs: exact match only, except the http loopback rule (any port, same path, no query or fragment).
   - `/token` errors must stay RFC 6749 shaped (`invalid_grant`, form-urlencoded input, `Cache-Control: no-store`).
   - Graph calls must only follow `nextLink`s on graph.microsoft.com and never log tokens.
   - Time-based logic must use the injected `TimeProvider`.
3. Report findings by severity, each as `path/to/file.cs:line — what is wrong and the concrete failure it causes`.
   Mark the ones that must be fixed `[BLOCKING]`. If nothing qualifies, output exactly `(none)`.
