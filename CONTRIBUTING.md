# Contributing to ContainerManager

Thanks for helping! Bug reports, ideas and pull requests are all welcome. Issues and pull requests can be written in English or Italian.

## Reporting a bug

Open an [issue](https://github.com/anSofts/ContainerManager/issues/new/choose) with:

- the app and version (macOS, Windows or Linux; shown in **About** or in the release name),
- the engine and its version (`docker version`, `podman version`, `container --version`, `kubectl version`),
- what you did, what you expected and what happened, with the error message shown by the app.

Please remove secrets from logs and screenshots before posting them.

## Project layout

| Folder | What it is | Language |
| --- | --- | --- |
| `native/` | macOS app (SwiftUI) with its own logic and tests | Swift |
| `core/` | Domain logic shared by the Windows and Linux apps, with xUnit tests | C# |
| `windows/` | Windows app (WPF) | C#, XAML |
| `linux/` | Linux app (GTK4 + libadwaita through Gir.Core) and packaging | C# |

A change to the engine logic usually belongs in `core/` **and** in `native/Sources/ManagerCore`, which implement the same behaviour in two languages.

## Building and testing

```sh
dotnet test core/tests/ManagerCore.Tests   # Windows and Linux logic (runs on both systems)
windows\build.ps1 -Test                    # Windows app
linux/build.sh --test                      # Linux app and .tar.gz
native/build.sh --test                     # macOS app (on a Mac, with Xcode)
```

The tests never need a real engine: `core/tests/FakeCli` stands in for `docker`, `podman` and `kubectl`, driven by JSON rules. The Linux app also has an interface self-test that opens every screen and saves a screenshot of each:

```sh
CONTAINERMANAGER_SELFTEST=/tmp/screens linux/build/containermanager
```

## Translations

The Windows and Linux apps are in English, with an Italian translation used on Italian systems. Texts live in two resource catalogs in `core/ManagerCore`:

- `Messages.resx` / `Messages.it.resx`: messages from the engine logic (errors, progress);
- `UiText.resx` / `UiText.it.resx`: labels, buttons and prompts of both interfaces.

Add a text to the English file and to every translation with the same key; `{0}`, `{1}`… placeholders must match (`LocalizationTests` checks it). A new language is a new `*.xx.resx` pair. To try a language without changing the system one, set `CONTAINERMANAGER_LANGUAGE`, e.g. `CONTAINERMANAGER_LANGUAGE=en`.

## Pull requests

- `main` is protected: every change goes through a pull request, and the Windows and Linux checks must pass before merging.
- Keep pull requests focused and explain *why* in the description.
- Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/), e.g. `fix(linux): …`, `feat(windows): …`, `docs: …`.
- Add or update tests for changes in behaviour.

## Principles

These keep the apps trustworthy; changes that weaken them need a very good reason:

- Engines are driven only through their official CLIs, with **separate arguments** and never through a shell.
- Secrets never appear on a command line; log lines that look like secrets are masked.
- The user's contexts, connections and namespaces are **read, never changed**: every command passes them explicitly.
- Destructive or hard-to-undo operations ask for confirmation and keep a way back (backups, stopped copies).
- No background services, no root or administrator rights.

## Releases

Maintainers publish a platform release by updating its version (`native/Info.plist` or `Directory.Build.props`) and pushing a `mac-vX.Y.Z`, `windows-vX.Y.Z` or `linux-vX.Y.Z` tag.

## License

By contributing you agree that your contributions are licensed under the [Apache License 2.0](LICENSE).
