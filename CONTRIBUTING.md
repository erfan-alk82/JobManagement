# Contributing

Thanks for helping. For anything larger than a small fix, please open an issue first so we can agree on the direction.

## Setup

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) or later and a full clone (the version is computed
from the git history, so `--depth 1` does not build). `net11.0` is only built with the .NET 11 SDK; CI always builds and
tests every framework. Or open the repository in
[GitHub Codespaces](https://codespaces.new/erfan-alk82/JobManagement), which has everything installed.

```bash
dotnet build                          # strict: analyzers run and warnings are errors
dotnet test
dotnet run --project SampleWorker     # console sample with every kind of job
dotnet run --project Playground       # browser playground on http://localhost:5080
```

The tests of `JobManagement.EntityFrameworkCore` start PostgreSQL and SQL Server in containers, so they need
[Docker](https://docs.docker.com/get-started/get-docker/) with Linux containers. Without it, leave them out:

```bash
dotnet test --filter "Category!=Database"
```

## Making a change

1. Branch from `main`.
2. Add a test that fails without your change. Engine tests use `EngineHarness`, which has a clock you control.
3. If you change the public API, `PublicApiTests` fails and writes `PublicApi.received.txt` next to the test binaries.
   Copy it over `Compatibility/PublicApi.approved.txt` in the test project that failed.
4. Describe user-visible changes under "Unreleased" in [CHANGELOG.md](CHANGELOG.md).
5. Open a pull request. CI builds and tests it on Linux and Windows.

Use [conventional commit](https://www.conventionalcommits.org) subjects such as `fix: keep lease during renewal`. They
become the release notes.

Packing compares the API with the baseline version in `JobManagement.csproj` and fails on breaking changes.

New members on `IJobStore` need a default implementation: users implement that interface, and an update must not break
their build.

## Releases

Merging to `main` publishes to NuGet automatically, see [docs/publishing.md](docs/publishing.md).

By contributing you agree that your work is licensed under [Apache-2.0](LICENSE), and to follow the
[code of conduct](CODE_OF_CONDUCT.md).
