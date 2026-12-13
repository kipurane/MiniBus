# Repository Guidelines

## Project Structure

`src/` contains the .NET packages, including transport-independent `MiniBus.Core`, Azure Functions and Service Bus adapters, SQL and Azure Storage persistence, analyzers, templates, and operational tooling. The tooling web client lives in `src/MiniBus.Tooling.Web/ClientApp/`. Matching test projects live under `tests/`. Runnable Billing, Inventory, and Aspire examples are in `samples/`; documentation is in `docs/` and package READMEs. OpenSpec requirements and changes live under `openspec/`.

## Build and Development

- `dotnet restore MiniBus.sln` restores solution dependencies.
- `dotnet build MiniBus.sln` builds the solution using the SDK selected by `global.json`.
- For infrastructure-free tests, use the [pull request checks](README.md#pull-request-checks). For the full suite with local services, use `./eng/test-integration.sh --solution`.
- For package, template or web build changes, run `python3 eng/verify-release.py`. See [pull request checks](README.md#pull-request-checks) for prerequisites and coverage.
- Run `npm ci` and `npm run build` in `src/MiniBus.Tooling.Web/ClientApp/` to install locked dependencies and validate frontend changes. The .NET project builds the client during pack and publish.
- `./eng/verify-templates.sh` verifies the project templates.
- `ACCEPT_EULA=Y ASPIRE_CONTAINER_RUNTIME=podman dotnet run --project samples/MiniBus.Samples.AppHost/MiniBus.Samples.AppHost.csproj` starts the local reference environment. See the sample README for prerequisites.

For SQL Server, Azurite or emulator verification, follow [local integration setup](README.md#run-local-integration-tests). The runner discovers the Podman socket and checks the Billing stack before testing.

## Coding Style and Architecture

Follow existing C# conventions: four-space indentation, PascalCase for public types and members, and camelCase for parameters and local variables. Keep nullable annotations enabled and prefer asynchronous APIs with cancellation tokens where existing interfaces support them. Keep business handlers and `MiniBus.Core` independent of Azure SDK and Functions trigger types. Follow the existing React and TypeScript conventions in the tooling client.

Consult `openspec/project.md` and the relevant capability specs in `openspec/specs/` when changing framework behavior. Use `GLOSSARY.md` for domain terminology. Apply SQL schema scripts in `src/MiniBus.Persistence.Sql/Schema/` in filename order; applications own schema deployment.

## Testing

Before implementation, trace configuration from launch through each consumer, including readiness probes, skip conditions and cleanup ownership. Review the completed implementation before final verification. Serialize builds and tests that share output directories. If code changes after a run, rerun affected checks and distinguish final results from earlier evidence. For verification changes, exercise isolation alongside existing services and confirm cleanup.

Tests use xUnit and are organized by package. Name test classes after the component and test methods after the behavior and expected outcome, such as `Resolve_RejectsUnknownIdentity`. Add focused regression tests for changed behavior. Run a single project with `dotnet test tests/MiniBus.Core.Tests/MiniBus.Core.Tests.csproj`; run the solution suite for cross-package changes. Live Azure Service Bus tests require explicit opt-in and a dedicated namespace. See the test READMEs for infrastructure configuration.

SQL and Azure Storage integration tests can use external services through `MINIBUS_SQLSERVER_TEST_CONNECTION_STRING` and `MINIBUS_AZURE_STORAGE_TEST_CONNECTION_STRING`. Live Azure Service Bus tests require `MINIBUS_RUN_LIVE_AZURE_SERVICEBUS_TESTS=true` and `MINIBUS_AZURE_SERVICEBUS_CONNECTION_STRING`. Infrastructure-dependent tests may skip when their prerequisites are unavailable; report those skips with test results.

## Commits and Pull Requests

Recent commits use short imperative subjects, sometimes with prefixes such as `feat:`, `docs:`, or `chore:`. Keep each commit focused. In pull requests, describe the behavior and motivation, link relevant issues or OpenSpec changes, and report the tests run and any skipped infrastructure checks. Include screenshots for visible tooling UI changes.

## Configuration and OpenSpec

Keep credentials out of source control and test output. Use environment variables or local settings for connection strings. Check `openspec list` and `openspec status --change <name>` when working on a change, and keep its task checklist aligned with completed work.
