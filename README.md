# WPAD / PAC File Manager

A portable, dependency-free Windows desktop tool for managing corporate **PAC files**
(Proxy Auto-Config) distributed via **WPAD**. It replaces hand-editing of the
`FindProxyForURL` JavaScript with a structured, validated and auditable workflow.

- **Single portable `.exe`** — no installer, no admin rights, no .NET SDK, no runtime
  beyond what Windows 10/11 already ships with.
- **Zero third-party dependencies** — custom JavaScript parser, generator, validator,
  JSON store and DNS. Nothing to download, easy to security-review.
- **No code execution** — PAC files are JavaScript, but this tool only ever *parses and
  analyzes* them statically. It never runs the script.

## Why

A PAC file is evaluated top-to-bottom and the **first matching rule wins**. A mistake in
rule order or syntax can misroute traffic for the whole organization. This tool makes the
rules visible, checks them, and keeps a per-file history so changes are safe and reversible.

## Features

- Import / export real `.pac` / `.dat` files with lossless round-trip: disabled rules, all
  comments and statements the tool does not model come back in place, and the file keeps
  its encoding (UTF-8, with or without BOM, or a legacy code page such as Windows-1251).
- Structured rule table instead of raw JavaScript; add / edit / delete / enable / disable
  rules and **move them up / down** (right-click menu, `Ctrl+↑` / `Ctrl+↓`).
- **Find** rules by any text in them (`Ctrl+F`, `Esc` shows all). Rules with errors (✖) or warnings (▲)
  are marked in the table; double-click a problem in the list below to go to its rule.
- Keyboard: `Enter` edit, `Space` on/off, `Delete` delete, `F5` check, `Ctrl+S` save to file, `Ctrl+O` import, `Ctrl+N` new file.
- Editable **default action** (the final fall-through `return`).
- **Rule editor** — the condition is a list of domains, patterns and subnets with its own
  search; paste many at once, repeated ones are skipped. Proxies are chosen from the allowed
  ones or typed. Any condition can also be edited as text; one with `&&` or `!` at its top always is.
- **Validation** in three passes: security (forbids `eval`/`Function`/host objects,
  prototype-chain escapes, redefinition of PAC built-ins, DNS lookups and proxies computed from
  the request (values are followed through variables and helper functions), undefined names,
  unknown calls, loops that may never end and JS constructs the parser cannot vet; plain string
  methods, regular expressions, arrays and `for` loops are allowed), structure (unknown functions with
  suggestions, argument counts, IP/mask, port ranges, unreachable code), and **shadowing**
  (unreachable / duplicate / conflicting rules). Every write — save, export, restore from
  history, CLI export — goes through one gate that vets the exact text being written; a file
  with warnings or errors **cannot be saved, exported, written back by a history restore, or simulated**.
- **Duplicate / overlap warning** when adding a rule already covered by an existing one.
- **Simulator** — three-valued (true / false / unknown) evaluation of a URL against the
  rules: the answer first, then every rule with the reason, and a button that goes to the rule. No JavaScript executed, no network needed.
  Code between the rules (functions, `for` loops, arrays, regular expressions) is evaluated too,
  by a small built-in evaluator, not a JavaScript engine. What it cannot follow is reported as unknown.
- **DNS check** — resolve the domains used in rules to spot stale entries (in the background).
- **Per-file version history** with restore (shows what will change and asks first); **multiple files open at once** without re-importing.
  Histories live in a `history` folder next to the `.exe` (Settings → History folder to pick
  another, e.g. one shared by the admins) — deliberately **not** next to the PAC file, whose
  folder is usually the web server's, where anyone could download old rules and admin names.
  History files found next to a PAC (older versions kept them there) are moved automatically.
- **Safe saving** — writes are atomic (a failed save never leaves a truncated `wpad.dat`
  behind); the tool warns before overwriting a file someone else changed on disk, merges
  the history when two admins save the same file, sets a damaged history file aside instead
  of failing, and marks unsaved changes (`*`) and asks before discarding them.
- **Light / dark theme** (Settings → Theme; "Match Windows" follows the system setting).
- Headless **CLI** for batch validation in CI / deployment scripts.

## Requirements

- Windows 10 / 11 (x64)
- .NET Framework 4.x — already built into Windows 10/11
- No administrator rights

## Quick start

Run the app from any **writable** folder (it stores its workspace and, by default, the
version history next to the `.exe`):

```
WpadManager.exe
```

Then **File → Import…** a `.pac`/`.dat` file (try [`examples/sample.pac`](examples/sample.pac)), edit rules,
press **Check**, and **Save to file**.

### Command line

```
WpadManager.exe --validate <file.pac>             # safety + structure + shadowing; exit 1 on errors
WpadManager.exe --simulate <file> <url> <host>    # route trace and result
WpadManager.exe --export <store.json> <out.pac>   # export rules from a JSON store; exit 1 (nothing written) on errors or warnings
WpadManager.exe --validate <file.pac> --allowed <lists.json>   # also for --export; default: wpad-allowed.json next to the exe
WpadManager.exe --help
WpadManager.exe --version
```

This is a windowed program, so PowerShell does not wait for it. To get the exit code in a script:

```powershell
$p = Start-Process .\WpadManager.exe -ArgumentList '--export','store.json','out.pac' -Wait -PassThru
$p.ExitCode
```

## Build from source

No .NET SDK, MSBuild or NuGet required — the build uses the **in-box** `csc.exe` compiler.

```powershell
powershell -ExecutionPolicy Bypass -File build/build.ps1            # Core.dll + run tests
powershell -ExecutionPolicy Bypass -File build/build.ps1 -App       # + WpadManager.exe (GUI)
powershell -ExecutionPolicy Bypass -File build/build.ps1 -NoTests   # skip running tests
```

`-App` compiles the Core and App sources together into one portable `winexe`
(`build/out/WpadManager.exe`), so no separate `Core.dll` is needed in production.
The C# language level is kept at 5.0 for in-box-compiler compatibility.

## Architecture

Two layers: a dependency-free **Core** engine (all logic) and a thin **App** layer
(WinForms GUI + CLI). Both compile into one executable.

```
IMPORT   .pac/.dat text
            |
            v
         Lexer -> Parser (AST) -> Safety check (AST walk)
                              \
                               -> Recognizer -> RuleSet
                                  (rules + default action + verbatim unparsed blocks)

EDIT     RuleSet <-> GUI table / rule editor
ANALYZE  RuleSet  -> Validator + Shadowing + Simulator
EXPORT   RuleSet  -> Generator -> .pac/.dat text
PERSIST  Store(RuleSet + Versions + Audit) <-> JSON sidecar
```

Because PAC is JavaScript, the tool uses its own lexer, recursive-descent parser and AST
rather than text matching; constructs it does not model are preserved verbatim, so
import/export is lossless.

## Project structure

| Path | Contents |
|------|----------|
| `src/WpadManager.Core/Parser`    | Lexer, JS parser, recognizer (AST → rules), importer |
| `src/WpadManager.Core/Generator` | PAC generator (rules → `.pac` text) |
| `src/WpadManager.Core/Model`     | Rule/action model, action parse/format, PAC functions |
| `src/WpadManager.Core/Validate`  | Structural validation + import-time security gate |
| `src/WpadManager.Core/Analyze`   | Shadowing / duplicate analysis |
| `src/WpadManager.Core/Simulate`  | Three-valued simulator, evaluator for the JavaScript subset |
| `src/WpadManager.Core/Storage`   | JSON store: versions, audit, workspace |
| `src/WpadManager.Core/Resolve`   | DNS check of rule domains |
| `src/WpadManager.App`            | WinForms GUI, dialogs, CLI, i18n, entry point |
| `tests/WpadManager.Tests`        | Test suite (Core only) |
| `build/build.ps1`                | Build script |

## Data storage

Plain, human-readable JSON, created next to the app and next to each file:

- `wpad-workspace.json` (next to the `.exe`) — open files, active file, theme. A file that
  cannot be opened at startup stays in the list, marked ⚠; select it to try again.
- `wpad-allowed.json` (next to the `.exe`) — allowed domains and proxies, see below.
- `<name>.dat.history.json` (next to each file) — that file's version snapshots and audit log.

These are git-ignored in this repo (they hold environment-specific data).

## Allowed domains and proxies

**Settings → Allowed domains and proxies…** holds two lists. **Check** then reports every domain and
proxy that is not listed, and such a file cannot be saved, exported or restored. An empty list is not
checked. **Add from the open file** fills the lists from a file you trust.

```json
{ "Domains": ["example.com"], "Proxies": ["proxy.example.com:3128", "backup.example.com"] }
```

- `example.com` includes its subdomains. A pattern that names no domain, such as `*ads*`, must be
  listed as it is written.
- A proxy without a port allows any port. The type (PROXY, SOCKS, HTTPS) is not compared.
- Loops, lists and functions in the file are followed too. A returned proxy that is put together in a way
  the check cannot follow is reported, not passed over.
- Not compared: IP addresses in conditions, disabled rules, and regular expressions (listed as information).
- Also not considered: a missing value joined to text, such as `"PROXY " + list[9]` past the end of the list.
- A broken `wpad-allowed.json` is an error: it never switches the check off.

## Contributing

Issues and pull requests are welcome. Please keep the **zero-dependency** and
**C# 5.0 / in-box compiler** constraints, and make sure `build/build.ps1` is green
(all tests pass) before submitting.

## License

[MIT](LICENSE) © 2026 rkubenov
