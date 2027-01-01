using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WindowAnchor.Models;
using WindowAnchor.Services;
using Xunit;

namespace WindowAnchor.Tests;

public class AppAdapterTests
{
    [Fact]
    public void ChromiumAdapter_CapturesPwaMetadataAndIdentity()
    {
        var adapter = new ChromiumWebAppAdapter(new WebAppService(
        [
            new WebAppInfo(
                "Chrome.App.app-id",
                @"C:\Users\Test\Desktop\Calendar.lnk",
                @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe",
                "--profile-directory=Default --app-id=app-id",
                "Calendar")
        ]));
        var window = Window("chrome", "Chrome.App.app-id");

        WorkspaceEntry entry = Assert.IsType<WorkspaceEntry>(adapter.TryCapture(Capture(window)));
        SavedWindowIdentity identity = adapter.EnrichIdentity(entry, WindowIdentityExtractor.FromSaved(entry));

        Assert.True(entry.IsWebApp);
        Assert.Equal("WEB_APP_SHORTCUT", entry.FileSource);
        Assert.Equal("Calendar", entry.WebAppName);
        Assert.Equal("chromium-web-app", identity.AppAdapterIdentity);
    }

    [Fact]
    public void Registry_UsesGenericFallback_WhenSpecializedAdapterDeclines()
    {
        var fallback = new RecordingAdapter("generic-win32", captureResult: Entry("fallback"));
        var declining = new RecordingAdapter("declining", canHandleWindow: true);
        var registry = new AppAdapterRegistry([declining], fallback);

        WorkspaceEntry entry = registry.Capture(Capture(Window("sample")));

        Assert.Equal("fallback", entry.ProcessName);
        Assert.True(declining.CaptureCalled);
        Assert.True(fallback.CaptureCalled);
    }

    [Fact]
    public void Registry_UsesAdapterLaunchDecision_WhenAdapterSuppliesOne()
    {
        var overrideAdapter = new RecordingAdapter(
            "test-app",
            canHandleEntry: true,
            launchDecision: LaunchDecision());
        var registry = new AppAdapterRegistry([overrideAdapter], new RecordingAdapter("generic-win32"));

        bool handled = registry.TryPlanLaunch(LaunchContext(Entry("test")), out RestoreLaunchDecision decision);

        Assert.True(handled);
        Assert.Same(overrideAdapter.LaunchDecision, decision);
    }

    [Fact]
    public void Registry_ExposesAdapterReadinessAndVerificationStrategies()
    {
        var readiness = new TestReadinessStrategy();
        var verification = new TestVerificationStrategy();
        var adapter = new RecordingAdapter(
            "test-app",
            readinessStrategy: readiness,
            placementVerificationStrategy: verification);
        var registry = new AppAdapterRegistry([adapter], new RecordingAdapter("generic-win32"));

        Assert.Same(readiness, Assert.Single(registry.ReadinessStrategies));
        Assert.Same(verification, Assert.Single(registry.PlacementVerificationStrategies));
    }

    [Fact]
    public void VsCodeAdapter_Captures_a_code_workspace_file_as_explicit_workspace_context()
    {
        using var directory = new TestDirectory();
        string workspace = Path.Combine(directory.Path, "Billing.code-workspace");
        File.WriteAllText(workspace, "{}");
        var adapter = new VsCodeWorkspaceAdapter(new CaptureResourceResolver(new JumpListService()));
        var window = new WindowRecord
        {
            ExecutablePath = @"C:\Apps\Code.exe",
            ProcessName = "Code",
            TitleSnippet = $"{workspace} - Visual Studio Code"
        };

        WorkspaceEntry entry = Assert.IsType<WorkspaceEntry>(adapter.TryCapture(Capture(window)));
        SavedWindowIdentity identity = adapter.EnrichIdentity(entry, WindowIdentityExtractor.FromSaved(entry));

        Assert.Equal(workspace, entry.LaunchArg);
        Assert.Equal(EditorWorkspaceKind.WorkspaceFile, entry.EditorWorkspaceKind);
        Assert.Equal(WindowIdentityExtractor.NormalizePath(workspace), identity.ProjectOrWorkspacePath);
        Assert.Equal("vs-code-workspace", identity.AppAdapterIdentity);
    }

    [Fact]
    public void VsCodeAdapter_uses_the_containing_folder_for_an_open_document()
    {
        using var directory = new TestDirectory();
        string project = Path.Combine(directory.Path, "Catalog");
        Directory.CreateDirectory(project);
        string document = Path.Combine(project, "README.md");
        File.WriteAllText(document, "# Catalog");
        var adapter = new VsCodeWorkspaceAdapter(new CaptureResourceResolver(new JumpListService()));
        var window = new WindowRecord
        {
            ExecutablePath = @"C:\Apps\Code.exe",
            ProcessName = "Code",
            TitleSnippet = $"{document} - Visual Studio Code"
        };

        WorkspaceEntry entry = Assert.IsType<WorkspaceEntry>(adapter.TryCapture(Capture(window)));

        Assert.Equal(document, entry.FilePath);
        Assert.Equal(project, entry.LaunchArg);
        Assert.Equal(EditorWorkspaceKind.Folder, entry.EditorWorkspaceKind);
    }

    [Fact]
    public void VsCode_workspace_identity_distinguishes_two_project_windows()
    {
        WorkspaceEntry billing = Entry("Code");
        billing.LaunchArg = @"C:\Projects\Billing\Billing.code-workspace";
        billing.EditorWorkspaceKind = EditorWorkspaceKind.WorkspaceFile;
        billing.Position.TitleSnippet = "Billing - Visual Studio Code";
        WorkspaceEntry catalog = Entry("Code");
        catalog.LaunchArg = @"C:\Projects\Catalog\Catalog.code-workspace";
        catalog.EditorWorkspaceKind = EditorWorkspaceKind.WorkspaceFile;
        catalog.Position.TitleSnippet = "Catalog - Visual Studio Code";
        LiveWindowIdentity[] liveWindows =
        [
            new()
            {
                Hwnd = (IntPtr)11,
                ExecutablePath = WindowIdentityExtractor.NormalizePath(billing.ExecutablePath),
                ProcessName = "code",
                WindowClassName = billing.WindowClassName,
                Title = "Billing - Visual Studio Code"
            },
            new()
            {
                Hwnd = (IntPtr)12,
                ExecutablePath = WindowIdentityExtractor.NormalizePath(catalog.ExecutablePath),
                ProcessName = "code",
                WindowClassName = catalog.WindowClassName,
                Title = "Catalog - Visual Studio Code"
            }
        ];

        WindowMatchResolution billingMatch = WindowMatchResolver.Resolve(
            WindowIdentityExtractor.FromSaved(billing), liveWindows);
        WindowMatchResolution catalogMatch = WindowMatchResolver.Resolve(
            WindowIdentityExtractor.FromSaved(catalog), liveWindows);

        Assert.Equal((IntPtr)11, billingMatch.SelectedCandidate?.Hwnd);
        Assert.Equal((IntPtr)12, catalogMatch.SelectedCandidate?.Hwnd);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void VsCode_planned_action_revalidates_with_real_filesystem_boundary(
        bool reuseExistingWindow,
        bool isWorkspaceFile)
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "wa-vscode-reval-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        string fakeCodeExe = Path.Combine(tempDir, "Code.exe");
        File.WriteAllText(fakeCodeExe, "");
        string targetPath = isWorkspaceFile
            ? Path.Combine(tempDir, "app.code-workspace")
            : Path.Combine(tempDir, "my-project");
        if (isWorkspaceFile)
            File.WriteAllText(targetPath, "{}");
        else
            Directory.CreateDirectory(targetPath);

        try
        {
            var entry = new WorkspaceEntry
            {
                ExecutablePath = fakeCodeExe,
                ProcessName = "Code",
                WindowClassName = "Chrome_WidgetWin_1",
                LaunchArg = targetPath,
                EditorWorkspaceKind = isWorkspaceFile
                    ? EditorWorkspaceKind.WorkspaceFile
                    : EditorWorkspaceKind.Folder,
                Position = new WindowRecord
                {
                    TitleSnippet = "my-project - Visual Studio Code",
                    NormalRight = 1200,
                    NormalBottom = 800,
                    ShowCmd = 1
                }
            };
            var snapshot = new WorkspaceSnapshot
            {
                WorkspaceId = "vscode-reval",
                Name = "VSCode",
                Monitors = [new MonitorInfo { MonitorId = "primary", Index = 0, BoundsRight = 1920, BoundsBottom = 1080, WorkAreaRight = 1920, WorkAreaBottom = 1040, Dpi = 96, IsPrimary = true }],
                Entries = [entry]
            };
            var boundary = new FileSystemRestoreResourceBoundary();
            var resources = new[]
            {
                boundary.Observe(0, RestoreResourceKind.Executable, fakeCodeExe),
                boundary.Observe(0, RestoreResourceKind.LaunchTarget, targetPath)
            };
            var live = reuseExistingWindow
                ? new[]
                {
                    WindowIdentityExtractor.FromLive(new IntPtr(10), 100, new WindowRecord
                    {
                        ExecutablePath = fakeCodeExe,
                        ProcessName = "Code",
                        ClassName = "Chrome_WidgetWin_1",
                        TitleSnippet = "other - Visual Studio Code",
                        NormalRight = 1200,
                        NormalBottom = 800,
                        ShowCmd = 1
                    })
                }
                : Array.Empty<LiveWindowIdentity>();
            var topology = new RestoreMonitorTopology
            {
                IsExactMatch = true,
                Monitors = [new RestoreMonitor("primary", 0, 0, 0, 1920, 1080, 96, true, 0, 0, 1920, 1040)]
            };

            RestorePlan plan = RestorePlanner.Build(
                snapshot,
                new RestoreLiveInventory { Windows = live, Resources = resources },
                topology,
                RestoreMode.Resume);

            RestoreAction openAction = Assert.Single(
                plan.Actions,
                action => action.Kind == RestoreActionKind.OpenResource);
            Assert.Equal(targetPath, openAction.ResourcePath);
            Assert.Contains(
                reuseExistingWindow ? "--reuse-window" : "--new-window",
                openAction.Arguments,
                StringComparison.Ordinal);

            RestoreResourceValidation valid = boundary.Revalidate(openAction);
            Assert.True(valid.IsAvailable, valid.Explanation);

            RestoreAction redacted = Assert.Single(
                plan.Redact().Actions,
                action => action.Kind == RestoreActionKind.OpenResource);
            Assert.DoesNotContain(tempDir, redacted.ResourcePath ?? "", StringComparison.OrdinalIgnoreCase);

            if (isWorkspaceFile)
                File.Delete(targetPath);
            else
                Directory.Delete(targetPath);

            RestoreResourceValidation missing = boundary.Revalidate(openAction);
            Assert.False(missing.IsAvailable);
            Assert.Equal(RestoreResourceAvailability.Missing, missing.Availability);
        }
        finally
        {
            try { Directory.Delete(tempDir, true); } catch { }
        }
    }

    [Fact]
    public void Registry_SupportsFreshLaunch_delegates_to_adapters()
    {
        var registry = AppAdapterRegistry.CreatePlanningDefault();
        var dedicatedBrowser = new WorkspaceEntry
        {
            ProcessName = "brave",
            IsDedicatedBrowserWindow = true,
            BrowserUrl = "https://example.test/"
        };
        var terminalWithTabs = new WorkspaceEntry
        {
            ProcessName = "WindowsTerminal",
            TerminalTabs = [new TerminalTab { StartingDirectory = @"C:\Temp" }]
        };
        var plainEditor = Entry("notepad");

        Assert.True(registry.SupportsFreshLaunch(dedicatedBrowser));
        Assert.True(registry.SupportsFreshLaunch(terminalWithTabs));
        Assert.False(registry.SupportsFreshLaunch(plainEditor));
    }

    private static AppAdapterCaptureContext Capture(WindowRecord window) => new(
        window,
        SaveFiles: true,
        new CaptureResourceSearchBudget(
            enabled: false,
            limit: TimeSpan.Zero,
            CancellationToken.None),
        Progress: null,
        ResourceProgressCurrent: 1,
        ResourceProgressTotal: 1,
        BuildFullJumpListCache: false);

    private static AppAdapterLaunchContext LaunchContext(WorkspaceEntry entry) => new(
        0,
        entry,
        HasSelectedMatch: false,
        CorrectResourceMatched: false,
        PreferFreshInstance: false,
        BrowserSessionScheduled: false,
        Array.Empty<RunningApplicationIdentity>(),
        new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<(int EntryIndex, RestoreResourceKind Kind), RestoreResourceObservation>(),
        new RestoreTargetPlacement(
            "monitor",
            0,
            RestoreMonitorMappingKind.ExactStableId,
            0,
            0,
            800,
            600,
            1,
            96,
            96,
            false));

    private static RestoreLaunchDecision LaunchDecision() => new(
        RestoreLaunchRequirement.None("Adapter launch test."),
        Array.Empty<RestoreAction>(),
        false,
        false,
        false,
        Array.Empty<RestorePlanIssue>(),
        Array.Empty<RestorePlanIssue>());

    private static WindowRecord Window(string processName, string appUserModelId = "") => new()
    {
        ProcessName = processName,
        ExecutablePath = $@"C:\Apps\{processName}.exe",
        AppUserModelId = appUserModelId,
        ClassName = "WindowClass",
        TitleSnippet = "Window"
    };

    private static WorkspaceEntry Entry(string processName) => new()
    {
        ProcessName = processName,
        ExecutablePath = $@"C:\Apps\{processName}.exe",
        Position = Window(processName)
    };

    private sealed class RecordingAdapter : IAppAdapter
    {
        private readonly bool _canHandleWindow;
        private readonly bool _canHandleEntry;
        private readonly WorkspaceEntry? _captureResult;

        internal RecordingAdapter(
            string name,
            bool canHandleWindow = false,
            bool canHandleEntry = false,
            WorkspaceEntry? captureResult = null,
            RestoreLaunchDecision? launchDecision = null,
            IAppReadinessStrategy? readinessStrategy = null,
            IWindowPlacementVerificationStrategy? placementVerificationStrategy = null)
        {
            Name = name;
            _canHandleWindow = canHandleWindow;
            _canHandleEntry = canHandleEntry;
            _captureResult = captureResult;
            LaunchDecision = launchDecision;
            ReadinessStrategy = readinessStrategy;
            PlacementVerificationStrategy = placementVerificationStrategy;
        }

        public string Name { get; }
        public RestoreLaunchDecision? LaunchDecision { get; }
        public bool CaptureCalled { get; private set; }
        public IAppReadinessStrategy? ReadinessStrategy { get; }
        public IWindowPlacementVerificationStrategy? PlacementVerificationStrategy { get; }
        public bool CanHandle(WindowRecord window) => _canHandleWindow;
        public bool CanHandle(WorkspaceEntry entry) => _canHandleEntry;

        public WorkspaceEntry? TryCapture(AppAdapterCaptureContext context)
        {
            CaptureCalled = true;
            return _captureResult;
        }

        public SavedWindowIdentity EnrichIdentity(WorkspaceEntry entry, SavedWindowIdentity identity) =>
            identity with { AppAdapterIdentity = Name };

        public bool TryPlanLaunch(AppAdapterLaunchContext context, out RestoreLaunchDecision decision)
        {
            decision = LaunchDecision!;
            return LaunchDecision != null;
        }
    }

    private sealed class TestReadinessStrategy : IAppReadinessStrategy
    {
        public string Name => "test-readiness";
        public bool CanHandle(SavedWindowIdentity identity) => true;
        public AppReadinessDecision Evaluate(AppReadinessContext context) =>
            new(AppReadinessState.ProcessStarted, "Adapter readiness test.");
    }

    private sealed class TestVerificationStrategy : IWindowPlacementVerificationStrategy
    {
        public string Name => "test-verification";
        public bool CanHandle(SavedWindowIdentity identity) => true;
        public WindowPlacementVerificationPolicy GetPolicy(RestorePlanEntry entry) =>
            WindowPlacementVerificationPolicy.Default;
    }
}
