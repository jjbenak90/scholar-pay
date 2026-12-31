using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace ScholarPay.UnitTests.Infra;

[Trait("Category", "Infra")]
[Trait("Category", "Security")]
public sealed partial class InfrastructureContractTests
{
	private const int MinSecretLength = 32;

	private static readonly string[] ScannedSourceExtensions =
	[
		".cs",
		".ts",
		".html",
		".json",
		".yml",
		".yaml",
	];

	private static readonly string[] IgnoredDirectorySegments =
	[
		$"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}",
		$"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
		$"{Path.DirectorySeparatorChar}node_modules{Path.DirectorySeparatorChar}",
		$"{Path.DirectorySeparatorChar}dist{Path.DirectorySeparatorChar}",
		$"{Path.DirectorySeparatorChar}.angular{Path.DirectorySeparatorChar}",
	];

	[Theory]
	[InlineData("mongodb", "scholarpay-mongodb", "27017:27017", "--replSet")]
	[InlineData("rabbitmq", "scholarpay-rabbitmq", "5672:5672", "15672:15672")]
	[InlineData("aspire-dashboard", "scholarpay-aspire-dashboard", "18888:18888", "4317:18889")]
	public void DockerCompose_RequiredInfrastructureServices_DefinePortsAndHealthchecks(
		string serviceName,
		string expectedContainerName,
		string expectedPrimaryPort,
		string expectedFeatureToken)
	{
		var repoRoot = LocateRepoRoot();
		var composePath = Path.Combine(repoRoot, "infra", "docker-compose.yml");
		File.Exists(composePath).Should().BeTrue();

		var composeContent = File.ReadAllText(composePath);
		var serviceBlock = ExtractYamlServiceBlock(composeContent, serviceName);

		serviceBlock.Should().NotBeNullOrWhiteSpace($"service '{serviceName}' must be defined in infra/docker-compose.yml");
		serviceBlock.Should().Contain($"container_name: {expectedContainerName}");
		serviceBlock.Should().Contain(expectedPrimaryPort);
		serviceBlock.Should().Contain(expectedFeatureToken);
		serviceBlock.Should().Contain("healthcheck:", $"service '{serviceName}' must declare a Docker healthcheck");
		serviceBlock.Should().Contain("test:", $"service '{serviceName}' healthcheck must specify a test probe");
		serviceBlock.Should().Contain("interval:");
		serviceBlock.Should().Contain("retries:");

		if (string.Equals(serviceName, "mongodb", StringComparison.Ordinal))
		{
			serviceBlock.Should().Contain("rs0", "MongoDB must run as replica set rs0 for multi-document ACID transactions");
		}

		if (string.Equals(serviceName, "rabbitmq", StringComparison.Ordinal))
		{
			serviceBlock.Should().Contain(
				"gosu",
				"RabbitMQ healthcheck must drop root via gosu so early probes cannot create a root-owned .erlang.cookie");
		}
	}

	[Theory]
	[InlineData("MONGO_CONNECTION_STRING", "replicaSet=rs0")]
	[InlineData("MONGO_CONNECTION_STRING", "27017")]
	[InlineData("RABBITMQ_HOST", "localhost")]
	[InlineData("RABBITMQ_USER", "guest")]
	[InlineData("RABBITMQ_PASS", "guest")]
	[InlineData("OTEL_EXPORTER_OTLP_ENDPOINT", "http://localhost:4317")]
	[InlineData("JWT_SIGNING_KEY", "ReplaceInProduction")]
	[InlineData("WEBHOOK_SECRET", "ReplaceInProduction")]
	public void EnvExample_ConfigurationContract_MatchesComposePortsAndContainsNoLiveKeys(
		string key,
		string expectedSubstring)
	{
		var repoRoot = LocateRepoRoot();
		var envPath = Path.Combine(repoRoot, ".env.example");
		File.Exists(envPath).Should().BeTrue();

		var entries = ParseEnvFile(File.ReadAllText(envPath));
		entries.Should().ContainKey(key, $".env.example must document '{key}'");

		var value = entries[key];
		value.Should().NotBeNullOrWhiteSpace($"'{key}' must have a local default in .env.example");
		value.Should().Contain(expectedSubstring);
		LiveSecretRegex().IsMatch($"{key}={value}").Should().BeFalse($"'{key}' in .env.example must never contain a live secret");

		if (key is "JWT_SIGNING_KEY" or "WEBHOOK_SECRET")
		{
			value.Length.Should().BeGreaterThanOrEqualTo(
				MinSecretLength,
				$"'{key}' demo secret must still satisfy >= {MinSecretLength}-byte HMAC key strength");
		}
	}

	[Theory]
	[InlineData("src")]
	[InlineData("apps/web/src")]
	[InlineData("infra")]
	public void TrackedNonTestSourceTrees_SecurityAndPciScan_ContainZeroLiveSecretsOrRawPanLiterals(
		string relativeDirectory)
	{
		var repoRoot = LocateRepoRoot();
		var targetDir = Path.Combine(repoRoot, relativeDirectory.Replace('/', Path.DirectorySeparatorChar));
		Directory.Exists(targetDir).Should().BeTrue($"directory '{relativeDirectory}' must exist");

		var files = Directory
			.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories)
			.Where(path => ScannedSourceExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase))
			.Where(path => !path.EndsWith(".spec.ts", StringComparison.OrdinalIgnoreCase))
			.Where(path => !IgnoredDirectorySegments.Any(seg => path.Contains(seg, StringComparison.OrdinalIgnoreCase)))
			.ToArray();

		// Anti-vacuity guard: ensure every scanned tree contains actual source files.
		files.Should().NotBeEmpty($"'{relativeDirectory}' must contain non-test source files");

		var findings = new List<string>();
		foreach (var file in files)
		{
			var content = File.ReadAllText(file);
			var relPath = Path.GetRelativePath(repoRoot, file);

			if (LiveSecretRegex().IsMatch(content))
			{
				findings.Add($"Live secret pattern found in {relPath}");
			}

			if (RawPanLiteralRegex().IsMatch(content))
			{
				findings.Add($"Raw card PAN literal found in {relPath}");
			}
		}

		findings.Should().BeEmpty("non-test source files must never contain live secrets or raw 16-digit card PANs");
	}

	[Theory]
	[InlineData("AGENTS.md")]
	[InlineData(".github/copilot-instructions.md")]
	[InlineData(".github/CODEOWNERS")]
	[InlineData(".github/PULL_REQUEST_TEMPLATE.md")]
	[InlineData(".github/dependabot.yml")]
	[InlineData(".github/workflows/cd-containers.yml")]
	[InlineData(".github/workflows/codeql.yml")]
	[InlineData(".github/workflows/release-please.yml")]
	[InlineData("release-please-config.json")]
	[InlineData(".release-please-manifest.json")]
	[InlineData("stryker-config.json")]
	[InlineData("infra/docker-compose.grafana.yml")]
	[InlineData("infra/grafana/dashboards/scholarpay-overview.json")]
	[InlineData("infra/grafana/provisioning/alerts.yaml")]
	[InlineData("scripts/compose-smoke-test.py")]
	[InlineData("tests/ScholarPay.ArchTests/ArchitectureBoundaryTests.cs")]
	[InlineData("tests/ScholarPay.IntegrationTests/Golden/openapi-billing.golden.json")]
	[InlineData("tests/ScholarPay.UnitTests/Contracts/Golden/wire-contracts.golden.json")]
	public void RepositoryGovernanceAndContractArtifacts_MustExistAndBeNonEmpty(string relativePath)
	{
		var repoRoot = LocateRepoRoot();
		var fullPath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));

		File.Exists(fullPath).Should().BeTrue($"required guardrail/contract artifact '{relativePath}' must exist");
		new FileInfo(fullPath).Length.Should().BeGreaterThan(0, $"'{relativePath}' must not be empty");
	}

	[Theory]
	[InlineData("docker compose -f infra/docker-compose.yml config --quiet")]
	[InlineData("docker compose -f infra/docker-compose.yml -f infra/docker-compose.grafana.yml config --quiet")]
	[InlineData("scripts/compose-smoke-test.py")]
	[InlineData("~/.nuget/packages")]
	[InlineData("~/.cache/ms-playwright")]
	[InlineData("dorny/test-reporter@")]
	public void CiWorkflow_Jobs_ValidateComposeCachingAndInlineTestReporting(string expectedCommandFragment)
	{
		var repoRoot = LocateRepoRoot();
		var ciPath = Path.Combine(repoRoot, ".github", "workflows", "ci.yml");
		File.Exists(ciPath).Should().BeTrue();

		var ciContent = File.ReadAllText(ciPath);
		ciContent.Should().Contain(
			expectedCommandFragment,
			$"CI workflow must include '{expectedCommandFragment}'");
	}

	[Theory]
	[InlineData("src/ScholarPay.Billing.Api/Dockerfile")]
	[InlineData("src/ScholarPay.Reconciliation.Api/Dockerfile")]
	[InlineData("src/ScholarPay.Gateway.Mock/Dockerfile")]
	[InlineData("src/ScholarPay.Payments.Worker/Dockerfile")]
	[InlineData("apps/web/Dockerfile")]
	[InlineData("aquasecurity/trivy-action")]
	[InlineData("upload-sarif")]
	[InlineData("sbom: true")]
	[InlineData("actions/attest-build-provenance")]
	public void CdContainersWorkflow_MatrixAndSupplyChain_CoversAllServicesAndSecurityGates(string expectedToken)
	{
		var repoRoot = LocateRepoRoot();
		var workflowPath = Path.Combine(repoRoot, ".github", "workflows", "cd-containers.yml");
		File.Exists(workflowPath).Should().BeTrue();

		var content = File.ReadAllText(workflowPath);
		content.Should().Contain(
			expectedToken,
			$"CD container workflow must include '{expectedToken}'");

		if (expectedToken.EndsWith("Dockerfile", StringComparison.Ordinal))
		{
			var dockerfilePath = Path.Combine(repoRoot, expectedToken.Replace('/', Path.DirectorySeparatorChar));
			File.Exists(dockerfilePath).Should().BeTrue($"referenced Dockerfile '{expectedToken}' must exist");
		}
	}

	[Theory]
	[InlineData("package-ecosystem: \"nuget\"")]
	[InlineData("package-ecosystem: \"npm\"")]
	[InlineData("package-ecosystem: \"docker\"")]
	[InlineData("package-ecosystem: \"docker-compose\"")]
	[InlineData("package-ecosystem: \"github-actions\"")]
	[InlineData("prefix: \"chore(deps)\"")]
	[InlineData("prefix: \"chore(docker)\"")]
	[InlineData("prefix: \"ci(deps)\"")]
	[InlineData("version-update:semver-major")]
	public void DependabotConfig_AllEcosystems_UseGroupedUpdatesAndConventionalPrefixes(string expectedToken)
	{
		var repoRoot = LocateRepoRoot();
		var dependabotPath = Path.Combine(repoRoot, ".github", "dependabot.yml");
		File.Exists(dependabotPath).Should().BeTrue();

		var content = File.ReadAllText(dependabotPath);
		content.Should().Contain(
			expectedToken,
			$".github/dependabot.yml must configure '{expectedToken}'");
	}

	[Theory]
	[InlineData("language: csharp")]
	[InlineData("build-mode: manual")]
	[InlineData("language: javascript-typescript")]
	[InlineData("build-mode: none")]
	[InlineData("queries: security-extended")]
	public void CodeQlWorkflow_LanguagesAndQueries_CoversCSharpAndTypeScript(string expectedToken)
	{
		var repoRoot = LocateRepoRoot();
		var codeqlPath = Path.Combine(repoRoot, ".github", "workflows", "codeql.yml");
		File.Exists(codeqlPath).Should().BeTrue();

		var content = File.ReadAllText(codeqlPath);
		content.Should().Contain(
			expectedToken,
			$".github/workflows/codeql.yml must configure '{expectedToken}'");
	}

	[Theory]
	[InlineData("ci.yml")]
	[InlineData("pr-guardrails.yml")]
	[InlineData("cd-containers.yml")]
	[InlineData("codeql.yml")]
	[InlineData("release-please.yml")]
	public void GitHubWorkflows_ActionReferences_MustBePinnedTo40CharCommitShas(string workflowFileName)
	{
		var repoRoot = LocateRepoRoot();
		var workflowPath = Path.Combine(repoRoot, ".github", "workflows", workflowFileName);
		File.Exists(workflowPath).Should().BeTrue();

		var usesLines = File.ReadAllLines(workflowPath)
			.Select(line => line.Trim())
			.Where(line => line.StartsWith("uses:", StringComparison.Ordinal) || line.StartsWith("- uses:", StringComparison.Ordinal))
			.ToArray();

		usesLines.Should().NotBeEmpty($"workflow '{workflowFileName}' must reference at least one GitHub Action");

		foreach (var usesLine in usesLines)
		{
			PinnedActionShaRegex().IsMatch(usesLine).Should().BeTrue(
				$"workflow '{workflowFileName}' action reference '{usesLine}' must be pinned to an immutable 40-char commit SHA");
		}
	}

	[Theory]
	[InlineData("googleapis/release-please-action@")]
	[InlineData("./.github/workflows/cd-containers.yml")]
	[InlineData("release-please-config.json")]
	[InlineData(".release-please-manifest.json")]
	public void ReleasePleaseWorkflow_Configuration_TriggersReleaseAndPublishesSemVerContainers(string expectedToken)
	{
		var repoRoot = LocateRepoRoot();
		var workflowPath = Path.Combine(repoRoot, ".github", "workflows", "release-please.yml");
		File.Exists(workflowPath).Should().BeTrue();

		var content = File.ReadAllText(workflowPath);
		content.Should().Contain(
			expectedToken,
			$".github/workflows/release-please.yml must configure '{expectedToken}'");
	}

	[Theory]
	[InlineData("src/ScholarPay.Billing.Api/Dockerfile", "mcr.microsoft.com/dotnet/sdk:10.0", "mcr.microsoft.com/dotnet/aspnet:10.0")]
	[InlineData("src/ScholarPay.Reconciliation.Api/Dockerfile", "mcr.microsoft.com/dotnet/sdk:10.0", "mcr.microsoft.com/dotnet/aspnet:10.0")]
	[InlineData("src/ScholarPay.Gateway.Mock/Dockerfile", "mcr.microsoft.com/dotnet/sdk:10.0", "mcr.microsoft.com/dotnet/aspnet:10.0")]
	[InlineData("src/ScholarPay.Payments.Worker/Dockerfile", "mcr.microsoft.com/dotnet/sdk:10.0", "mcr.microsoft.com/dotnet/aspnet:10.0")]
	[InlineData("apps/web/Dockerfile", "node:22-alpine", "nginx/nginx-unprivileged:alpine-slim")]
	public void ServiceDockerfiles_BaseImages_MatchTargetLtsRuntimes(
		string relativePath,
		string expectedBuildImage,
		string expectedRuntimeImage)
	{
		var repoRoot = LocateRepoRoot();
		var dockerfilePath = Path.Combine(repoRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
		File.Exists(dockerfilePath).Should().BeTrue();

		var content = File.ReadAllText(dockerfilePath);
		content.Should().Contain(expectedBuildImage, $"'{relativePath}' must build on supported LTS image '{expectedBuildImage}'");
		content.Should().Contain(expectedRuntimeImage, $"'{relativePath}' must run on supported image '{expectedRuntimeImage}'");
	}

	private static string LocateRepoRoot()
	{
		var current = new DirectoryInfo(AppContext.BaseDirectory);
		while (current is not null)
		{
			if (File.Exists(Path.Combine(current.FullName, "AGENTS.md"))
				&& File.Exists(Path.Combine(current.FullName, "infra", "docker-compose.yml")))
			{
				return current.FullName;
			}

			current = current.Parent;
		}

		throw new InvalidOperationException("Could not locate repository root from test output directory.");
	}

	private static string ExtractYamlServiceBlock(string composeYaml, string serviceName)
	{
		var lines = composeYaml.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
		var header = $"  {serviceName}:";
		var startIdx = Array.FindIndex(lines, line => string.Equals(line, header, StringComparison.Ordinal));
		if (startIdx < 0)
		{
			return string.Empty;
		}

		var blockLines = new List<string> { lines[startIdx] };
		for (var i = startIdx + 1; i < lines.Length; i++)
		{
			var line = lines[i];
			if (!string.IsNullOrWhiteSpace(line) && !line.StartsWith("    ", StringComparison.Ordinal))
			{
				break;
			}

			blockLines.Add(line);
		}

		return string.Join('\n', blockLines);
	}

	private static Dictionary<string, string> ParseEnvFile(string content)
	{
		var result = new Dictionary<string, string>(StringComparer.Ordinal);
		foreach (var rawLine in content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
		{
			var line = rawLine.Trim();
			if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
			{
				continue;
			}

			var equalsIdx = line.IndexOf('=', StringComparison.Ordinal);
			if (equalsIdx <= 0)
			{
				continue;
			}

			var key = line[..equalsIdx].Trim();
			var value = line[(equalsIdx + 1)..].Trim();
			result[key] = value;
		}

		return result;
	}

	[GeneratedRegex(@"(sk_live_[0-9a-zA-Z]{16,}|pk_live_[0-9a-zA-Z]{16,}|DD_API_KEY=[0-9a-f]{32}|ghp_[0-9a-zA-Z]{30,}|AKIA[0-9A-Z]{16})", RegexOptions.CultureInvariant)]
	private static partial Regex LiveSecretRegex();

	[GeneratedRegex(@"(?<!\d)(?:4\d{3}|5[1-5]\d{2}|6011)[ -]?\d{4}[ -]?\d{4}[ -]?\d{4}(?!\d)", RegexOptions.CultureInvariant)]
	private static partial Regex RawPanLiteralRegex();

	[GeneratedRegex(@"^(?:-\s+)?uses:\s+(?:\./\.github/workflows/[A-Za-z0-9_.-]+\.yml|[A-Za-z0-9_.-]+/[A-Za-z0-9_./-]+@[0-9a-f]{40})(?:\s+#.*)?$", RegexOptions.CultureInvariant)]
	private static partial Regex PinnedActionShaRegex();
}
