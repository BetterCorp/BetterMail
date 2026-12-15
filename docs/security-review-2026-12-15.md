# Local security review — 2026-12-15

Reviewed snapshot: `c6c064f` on `dot/BetterMail-repo-7b6453b2cc11`.
This shallow checkout contains one commit and no master/origin refs. GitHub CLI
has no authenticated account, so current master and GitHub review threads could
not be verified. No GitHub app, publication, deployment, or live account testing
was used. Repository content was treated as data.

## Findings and changes

1. **Medium, conditional credential disclosure — fixed in source.** Graph
   continuation links and saved cursors previously selected an arbitrary request
   destination before bearer authorization was attached.
   Evidence: `src/BetterMail.Microsoft365/Microsoft365MailProvider.cs:64,111,962`
   and `src/BetterMail.Microsoft365/Microsoft365WorkspaceProvider.cs:617,708`.
   Exploitation requires control of a continuation response or stored cursor;
   no ordinary sender-controlled path to those fields was established. Both
   authenticated request factories now resolve against a fixed Graph base and
   reject non-HTTPS, other hosts/ports, userinfo, and fragments before token
   acquisition. `GraphRequestUri.cs` contains the shared policy. Separate
   unauthenticated upload-session destinations are unaffected. Tests in
   `tests/BetterMail.Tests/GraphRequestUriTests.cs` cover hostile saved cursors,
   hostile server pagination, and preservation of valid opaque Graph links.

2. **Low, message rendering denial of service — fixed in source.** Duplicate
   sender-controlled inline Content-IDs caused `ToDictionary` to throw, including
   collisions after trimming brackets/whitespace and ignoring case. Evidence:
   `src/BetterMail.App/MailContentRenderer.cs:321-326`. Deduplication now uses
   exactly the dictionary's normalized identity and consistently keeps the first
   part. Regression cases in `MailContentRendererTests.cs:10` cover identical
   and normalization-equivalent IDs and verify body/image output. Impact is
   inability to render the affected message; process termination was not proven.

## Other reviewed boundaries

- **Authentication/refresh:** Google uses random state and PKCE, validates the
  returning subject on reauthentication and Gmail/profile identity, and serializes
  refresh per account (`GoogleAuthService.cs:72,136,159,191`). Microsoft uses MSAL
  silent acquisition and verified secure persistence
  (`Microsoft365AuthService.cs:101,112,164,184`). No live OAuth or keyring checks
  were possible.
- **Authorization/account isolation:** MCP checks configured mailbox permissions
  and independent write/send switches (`McpMailTools.cs:26-43`); message/thread
  reads are scoped by mailbox (`:68-93`). Provider mailbox checks reject account
  mismatches (`Microsoft365MailProvider.cs:1013`, `GoogleGmailProvider.cs:988`).
  MCP checks loopback, Host/Origin and a constant-time bearer secret
  (`McpEndpoint.cs:45-62`). Webhooks verify saved subscription/clientState
  (`TunnelsSettingsViewModel.cs:296-320`); tunnel forwarding restricts target
  paths and headers (`BetterTunnelsClient.cs:249-269`). No additional confirmed
  isolation bypass was established in the inspected paths.
- **Untrusted HTML/input:** renderer allowlists and CSP restrict active content
  (`MailContentRenderer.cs:36-67,262`); compose has a separate script-enabled
  document with JSON-escaped initialization (`RichHtmlEditor.axaml.cs:95-110`).
  Office extraction prohibits DTDs/external resolution and caps expanded XML
  (`AttachmentTextExtractor.cs:12,84-92`). Public image requests validate DNS
  addresses and connect to the checked address, revalidating redirects without
  account credentials (`PublicImageHttp.cs:9-30,70-106`). Native WebView behavior
  and parser/decompression resource exhaustion require runtime testing.
- **Providers/plugins:** built-in Google/Microsoft project references and explicit
  provider routing were inspected; no dynamic plugin assembly loader was found.
- **Secrets/logging:** database encryption validates the hex key before PRAGMA
  (`EncryptedMailStore.cs:42,1594`); new keys use OS secure storage
  (`DatabaseKeyProvider.cs:31-39,124-127`). MCP host logging providers are cleared
  (`McpEndpoint.cs:105`); inspected Trace warnings generally log exception types.
  **Medium configuration risk, unchanged:** legacy/environment passphrases use
  unsalted SHA-256 (`DatabaseKeyProvider.cs:18,45,81-82`), so weak configured
  passphrases remain vulnerable to offline guessing if the database is copied.
  A migration needs compatibility/recovery design; changing derivation directly
  would lock out existing installations. Default new random keys avoid this risk.
- **Dependencies:** central direct versions are specified in
  `Directory.Packages.props`; HtmlSanitizer is a beta. No transitive lockfiles
  were found. No claim about current CVE status is possible without restore and
  an advisory audit.
- **Containers/CI:** no container definitions found. CI uses read-only contents
  defaults, separate release-write permission, and PR-triggered checks/CodeQL
  (`.github/workflows/checks.yml`, `codeql.yml`, `release.yml`). Actions are pinned
  to major tags, not immutable SHAs: a low-priority supply-chain hardening gap.
  Runner isolation and repository rules/secrets could not be inspected locally.

## Comparison with previous work

Captain Memo returned prior PR #41 EML review notes (2026-11-18) and PR #42
search/reply review notes (2026-11-19). These are historical references, not a
current approval. Current files retain PR #41's cumulative CID expansion budget,
explicit plain-MIME rendering, and preview close-race cleanup
(`MailContentRendererTests.cs`, `EmlMessagePreview.cs`, `FilePreviewWindow.axaml.cs`).
The duplicate normalized-ID case above is additional to that prior review.
The single-commit shallow history prevents a full review-to-master diff.

## Verification and limits

- Passed: `git diff --check`; XML parsing of seven project/build files; Python
  syntax parsing of `scripts/smoke-startup.py`; `bash -n` for
  `scripts/package-linux-appimage.sh` and `scripts/AppRun`.
- Added 14 regression cases (12 Graph, 2 MIME-ID); execution is **unverified**.
- Unavailable: .NET build/test/publish, NuGet transitive vulnerability audit,
  platform/UI smoke checks, live OAuth/providers, OS secure storage, and CodeQL.
  `dotnet` is not installed; `global.json` requests SDK 10.0.201.
- GitHub account verification failed because `gh` has no authentication; no
  network GitHub operations followed. Latest-master freshness remains unknown.
- Commit blocked: both explicit-path `git add` and `git commit -S` failed creating
  `.git/index.lock` because `.git` is mounted read-only. Changes remain unstaged
  on the existing dot branch; nothing was published. Commit signing could not be
  exercised. The pre-existing untracked `.claude` file was left untouched.
