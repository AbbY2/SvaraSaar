# Contributing to SvaraSaar

Thank you for helping make SvaraSaar better. Bug reports, ideas, fixes and translations are all welcome.

## Ways to help

- **Report a bug**: open an [issue](https://github.com/AbbY2/SvaraSaar/issues/new/choose) with the steps, what you
  expected and what happened. The log in `%LOCALAPPDATA%\SvaraSaar\logs\svarasaar.log` helps a lot (it holds no
  transcript text, but please read it before you attach it).
- **Suggest a feature**: open an issue, or start a thread in [Discussions](https://github.com/AbbY2/SvaraSaar/discussions).
- **Share accuracy results**: how well SvaraSaar hears your language, accent or call app. Never attach real meeting
  audio or transcripts of other people.
- **Send a pull request**: for anything bigger than a small fix, please open an issue first so we can agree on the approach.

## Setting up

You need Windows 10 (2004) or later and the .NET 10 SDK or newer. Visual Studio is not required.

```powershell
git clone https://github.com/AbbY2/SvaraSaar.git
cd SvaraSaar
dotnet build SvaraSaar.slnx
dotnet test --project tests\SvaraSaar.Tests
dotnet run --project src\SvaraSaar.App
```

Use a separate data folder while developing, so your own meetings are never touched:

```powershell
$env:SVARASAAR_DATA_DIR = "$env:TEMP\svarasaar-dev"
```

[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) explains the solution layout, the command-line tool and the benchmarks.

## Pull requests

- Keep each pull request to one change, with a clear title and a short description of why.
- Add or update tests in `tests/SvaraSaar.Tests`. The tests need no microphone, model or network.
- Run `dotnet build` and `dotnet test` before pushing. Warnings are errors.
- Package versions live in `Directory.Packages.props`.
- Write user-facing text in plain, short English.

## Privacy rules (please read)

- Never commit anything from a data folder: databases, keys, transcripts, audio or settings.
- Never add code that sends transcripts or audio anywhere without the user turning it on.
- Transcript text is data, never instructions, for every AI step.

By contributing you agree that your contributions are licensed under the [MIT License](LICENSE), and to follow
the [Code of Conduct](CODE_OF_CONDUCT.md).
