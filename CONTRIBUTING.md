# Contributing to Autobots

Keep each change small and give it tests.

## Run locally

You need the .NET 10 SDK and Docker. Start the whole stack with:

```sh
dotnet run --project src/Autobots.AppHost
```

The [README](README.md#quick-start) has the first steps after the start.

## Checks before you open a PR

| Command | What it does |
| --- | --- |
| `dotnet build Autobots.slnx` | Builds every project. Analyzer warnings are errors. |
| `dotnet format Autobots.slnx --verify-no-changes` | Checks the format of the code. |
| `dotnet test Autobots.slnx` | Runs the unit and integration tests. The integration tests start Postgres with Testcontainers, so Docker must run. |

Tests are offline and deterministic: a fake model and fake computers replace the real ones.

## Secrets and configuration

- **Never** commit `.env` files or secrets.
- **Never** paste API keys, tokens, or passwords in issues or PRs.
- Use placeholders in examples (`your-model-key`, etc.).

## Pull requests

- Keep PRs small and easy to review.
- Title and describe it as [AGENTS.md](AGENTS.md) says: a plain-sentence title, then What, Why, Changes and Tested (the PR template has the headings).
- Link related issues when applicable.

## Contact

Report vulnerabilities privately through [GitHub security advisories](https://github.com/sahilsaini432/autobots/security/advisories/new). See [SECURITY.md](SECURITY.md).
