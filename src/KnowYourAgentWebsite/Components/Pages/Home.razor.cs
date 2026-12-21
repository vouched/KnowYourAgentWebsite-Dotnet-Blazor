using System.Globalization;
using Checkpoint.Core.Models;
using KnowYourAgentWebsite.Configuration;
using KnowYourAgentWebsite.Hosting;
using KnowYourAgentWebsite.Setup;
using KnowYourAgentWebsite.Simulation;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Options;

namespace KnowYourAgentWebsite.Components.Pages;

public sealed partial class Home(
	LocalDeveloperAccess localDeveloperAccess,
	UserSecretsStore userSecretsStore,
	TrafficSimulator trafficSimulator,
	IApplicationRestarter applicationRestarter,
	HostInstance hostInstance,
	IOptions<CheckpointCredentials> credentialsOptions,
	IOptions<SiteOptions> siteOptions,
	NavigationManager navigation,
	ILogger<Home> logger)
{
	internal const string ConnectFormName = "connect-project";
	internal const string SimulateFormName = "send-simulated-traffic";

	// Long enough for the browser to finish loading the "Restarting…" panel before the server stops
	static readonly TimeSpan _restartDelay = TimeSpan.FromSeconds(1);

	static readonly (VisitorKind Kind, string Heading)[] _visitorGroups =
	[
		(VisitorKind.AiAgent, "AI agents browsing for a person"),
		(VisitorKind.Bot, "Crawlers and scripts"),
	];

	bool _canUseDeveloperTools;
	bool _canSaveKeys;
	bool _isEditingKeys;
	bool _isRestartPending;
	bool _isSimulatorBusy;
	string? _saveError;
	SimulationReport? _report;

	[CascadingParameter]
	HttpContext? HttpContext { get; set; }

	// Blazor names the posted fields after the property the inputs are bound to, which is Form
	[SupplyParameterFromForm(Name = nameof(Form), FormName = ConnectFormName)]
	CheckpointCredentialsForm? SubmittedForm { get; set; }

	CheckpointCredentialsForm Form { get; set; } = new();

	CheckpointCredentials Credentials => credentialsOptions.Value;

	bool HasProjectId => Credentials.HasProjectId;

	// Step 2 is only done once the detections are on their way to the dashboard; without an API key they never leave this app
	bool IsTrafficSent => _report is { Delivery: DeliveryStatus.Delivered or DeliveryStatus.InProgress };

	protected override void OnInitialized()
	{
		_canUseDeveloperTools = localDeveloperAccess.IsAllowed(HttpContext);
		_canSaveKeys = _canUseDeveloperTools && userSecretsStore.IsAvailable;

		// The form model is only bound when it was just submitted, which keeps "Use a different project" open to show errors
		_isEditingKeys = SubmittedForm is not null;
		Form = SubmittedForm ?? new CheckpointCredentialsForm { ProjectId = Credentials.ProjectId };
	}

	async Task SaveKeysAsync()
	{
		// Defense in depth: the form is never rendered for remote requests, but never trust a POST on its own
		if (!_canSaveKeys || HttpContext is null || string.IsNullOrWhiteSpace(Form.ProjectId))
			return;

		var projectId = Form.ProjectId.Trim();

		// A blank API key is fine (the pixel only needs the Project ID), and removes any key saved for a previous project
		var apiKey = Form.ApiKey?.Trim();
		var values = new Dictionary<string, string?>
		{
			[CheckpointCredentials.ProjectIdKey] = projectId,
			[CheckpointCredentials.ApiKeyKey] = string.IsNullOrEmpty(apiKey) ? null : apiKey,
		};

		try
		{
			await userSecretsStore.SaveAsync(values, HttpContext.RequestAborted);
		}
		catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
		{
			LogSaveFailed(logger, exception, userSecretsStore.FilePath);
			_saveError = $"Your keys couldn't be saved: {exception.Message}";
			return;
		}

		LogSaved(logger, projectId, values[CheckpointCredentials.ApiKeyKey] is not null, userSecretsStore.FilePath);

		// Checkpoint reads its options once at startup, so restart the host (after this response is sent) to apply the keys
		_isRestartPending = true;
		HttpContext.Response.OnCompleted(() =>
		{
			applicationRestarter.ScheduleRestart(_restartDelay);
			return Task.CompletedTask;
		});
	}

	async Task SendTrafficAsync()
	{
		// Defense in depth: the button is never rendered for remote requests, but never trust a POST on its own
		if (!_canUseDeveloperTools || !HasProjectId || HttpContext is null)
			return;

		_report = await trafficSimulator.SendAsync(new Uri(navigation.BaseUri), HttpContext.RequestAborted);
		_isSimulatorBusy = _report is null;
	}

	string SourceUri(string path) => $"{siteOptions.Value.RepositoryUri.AbsoluteUri.TrimEnd('/')}/blob/main/{path}";

	string ReadmeUri(string section) => $"{siteOptions.Value.RepositoryUri.AbsoluteUri.TrimEnd('/')}#{section}";

	static string StepClass(bool isComplete, bool isCurrent) => isComplete ? "step--complete" : isCurrent ? "step--current" : "step--upcoming";

	static string VerdictLabel(SimulatedVisit visit) => visit.Class switch
	{
		DetectionClassType.AiAgent => "AI agent",
		DetectionClassType.Bot => "Bot",
		DetectionClassType.Human => "Human",
		DetectionClassType.IncompleteData => "Inconclusive",
		DetectionClassType.Unknown => "Unknown",
		_ => "Not analyzed",
	};

	static string VerdictTone(SimulatedVisit visit) => visit.Class switch
	{
		DetectionClassType.AiAgent => "agent",
		DetectionClassType.Bot => "bot",
		DetectionClassType.Human => "human",
		_ => "muted",
	};

	static string VerdictDetail(SimulatedVisit visit)
	{
		var confidence = visit.Confidence is > 0 and < 1
			? "<1%"
			: string.Create(CultureInfo.InvariantCulture, $"{Math.Round(visit.Confidence):0}%");

		var detectedAs = visit.DetectedAs is null ? confidence : $"{visit.DetectedAs} · {confidence}";

		return visit.WasAllowed ? detectedAs : $"{detectedAs} · blocked";
	}

	[LoggerMessage(Level = LogLevel.Information, Message = "Saved Vouched Checkpoint project {ProjectId} (API key added: {HasApiKey}) to {SecretsFilePath}")]
	static partial void LogSaved(ILogger logger, string projectId, bool hasApiKey, string? secretsFilePath);

	[LoggerMessage(Level = LogLevel.Error, Message = "Couldn't save Vouched Checkpoint keys to {SecretsFilePath}")]
	static partial void LogSaveFailed(ILogger logger, Exception exception, string? secretsFilePath);
}
