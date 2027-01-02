using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PolyPane.App.ViewModels;
using PolyPane.App.Views;
using PolyPane.Core.Traceability;
using Xunit;
using S = DocumentFormat.OpenXml.Spreadsheet;

[assembly: AvaloniaTestApplication(typeof(PolyPane.App.Tests.TestAppBuilder))]

// Avalonia headless owns a single dispatcher thread, so two test collections rendering at the
// same time race on the compositor's render loop and fail during cleanup. Running the App tests
// one at a time keeps the headless harness deterministic.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace PolyPane.App.Tests;

/// <summary>
/// Boots Avalonia headless with Skia so the view models can build V-model geometry
/// without a visible window.
/// </summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<Application>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

/// <summary>
/// Headless walkthrough of the explorer: the same view model the window binds to,
/// driven on the Avalonia dispatcher but without a visible window. Compiled bindings
/// cover the XAML wiring at build time; these tests cover what the commands do to the data.
/// </summary>
public sealed class TraceExplorerViewModelTests
{
    private const string Requirements = """
        ```polypane
        {"id":"STKH-001","kind":"StakeholderRequirement","title":"避障","processes":["SYS.1"],"links":["SYS2-001 refines"]}
        ```

        ```polypane
        {"id":"SYS2-001","kind":"SystemRequirement","title":"防夹力","processes":["SYS.2"],"links":["SYS3-001 allocated_to","SYS5-001 verified_by"]}
        ```

        ```polypane
        {"id":"SYS3-001","kind":"SystemArchitecture","title":"门控模块","processes":["SYS.3"],"links":["SYS4-001 verified_by"]}
        ```

        ```polypane
        {"id":"SYS4-001","kind":"SystemIntegrationTest","title":"集成验证","processes":["SYS.4"],"attributes":{"verification":"test","result":"pass"}}
        ```

        ```polypane
        {"id":"SYS5-001","kind":"SystemQualificationTest","title":"合格性验证","processes":["SYS.5"],"attributes":{"verification":"test","result":"pass"}}
        ```
        """;

    [AvaloniaFact]
    public async Task Scan_populates_the_explorer_and_its_assurance_without_a_ui()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var statuses = new List<string>();

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            statuses.Add);

        await viewModel.ScanAsync(temp.Root);

        Assert.Equal(temp.Root, viewModel.ProjectPath);
        Assert.Equal(5, viewModel.TableRows.Count);
        Assert.False(viewModel.IsEmpty);
        Assert.Contains(viewModel.Assessments, row => row.Process == "SYS.1" && row.IsReady);
        Assert.DoesNotContain(
            viewModel.Diagnostics,
            row => row.Message.Contains("duplicate", StringComparison.OrdinalIgnoreCase));
        Assert.NotEmpty(statuses);
    }

    [AvaloniaFact]
    public async Task Scanning_an_empty_folder_leaves_the_explorer_empty()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });

        await viewModel.ScanAsync(temp.Root);

        Assert.True(viewModel.IsEmpty);
        Assert.Empty(viewModel.TableRows);
        Assert.DoesNotContain(viewModel.Assessments, row => row.IsReady);
    }

    [AvaloniaFact]
    public async Task Apply_changes_writes_the_excel_edit_back_into_the_markdown()
    {
        using var temp = new TempDirectory();
        var sourcePath = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(sourcePath, Requirements);
        var excelPath = Path.Combine(temp.Root, "review.xlsx");
        ExcelTemplate.Write(excelPath, "系统需求", [
            ["ID", "标题", "负责人", "状态", "验证方法", "验证结果"],
            ["SYS2-001", "防夹力（评审后）", "李雷", "审核中", "测试", "通过"]
        ]);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            pickImportFile: _ => Task.FromResult<string?>(excelPath));

        await viewModel.ScanAsync(temp.Root);
        await viewModel.ImportCommand.ExecuteAsync(null);

        Assert.True(viewModel.CanApplyImportChanges);
        Assert.Contains(viewModel.ImportChecklist, entry => entry.CodeText == "DIFF CHANGE");

        await viewModel.ApplyImportCommand.ExecuteAsync(null);

        var updated = await File.ReadAllTextAsync(sourcePath);
        Assert.Contains("防夹力（评审后）", updated, StringComparison.Ordinal);
        Assert.Contains("\"owner\":\"李雷\"", updated, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"in_review\"", updated, StringComparison.Ordinal);
        Assert.False(viewModel.CanApplyImportChanges);
        Assert.Equal(5, viewModel.TableRows.Count);
    }

    [AvaloniaFact]
    public async Task Empty_folder_shows_the_three_step_welcome()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });

        await viewModel.ScanAsync(temp.Root);

        Assert.True(viewModel.IsEmpty);
        Assert.Equal("No trace items in this folder", viewModel.EmptyTitle);
        Assert.Equal(3, viewModel.WelcomeSteps.Count);
        Assert.All(viewModel.WelcomeSteps, step => Assert.NotNull(step.Command));
    }

    [AvaloniaFact]
    public async Task Scan_with_gaps_points_at_the_first_gap()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });

        await viewModel.ScanAsync(temp.Root);

        Assert.True(viewModel.HasNextStep);
        Assert.Contains("gap", viewModel.NextStepText, StringComparison.OrdinalIgnoreCase);

        viewModel.GoToNextStepCommand.Execute(null);

        Assert.NotNull(viewModel.SelectedNode);
        Assert.True(viewModel.SelectedNode!.HasGaps);
    }

    [Fact]
    public void Glossary_covers_every_process_the_rules_use()
    {
        foreach (var process in TraceProcessValues.All)
        {
            Assert.Contains(TraceGlossary.Entries, entry => entry.Term == process);
        }
    }

    [AvaloniaFact]
    public async Task Sections_start_collapsed_and_the_palette_opens_them()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });

        await viewModel.ScanAsync(temp.Root);

        Assert.True(viewModel.IsAssessExpanded);
        Assert.False(viewModel.IsDeliverExpanded);
        Assert.False(viewModel.IsConnectExpanded);
        Assert.False(viewModel.IsActivityExpanded);

        viewModel.OpenCommandPalette();
        viewModel.CommandPaletteText = "view deliver";
        var entry = viewModel.CommandPaletteItems
            .First(item => item.Label.Contains("deliver", StringComparison.OrdinalIgnoreCase));
        entry.RunCommand.Execute(null);

        Assert.True(viewModel.IsDeliverExpanded);

        viewModel.IsConnectExpanded = true;
        viewModel.IsActivityExpanded = true;
        viewModel.OpenCommandPalette();
        viewModel.CommandPaletteText = "view assess";
        entry = viewModel.CommandPaletteItems
            .First(item => item.Label.Contains("assess", StringComparison.OrdinalIgnoreCase));
        entry.RunCommand.Execute(null);

        Assert.True(viewModel.IsAssessExpanded);
        Assert.False(viewModel.IsDeliverExpanded);
        Assert.False(viewModel.IsConnectExpanded);
        Assert.False(viewModel.IsActivityExpanded);
    }

    [AvaloniaFact]
    public void Collapsed_headers_expose_live_status()
    {
        var viewModel = new TraceExplorerViewModel(
            () => string.Empty,
            _ => Task.CompletedTask,
            _ => { });

        Assert.Equal(viewModel.FeishuStatusText, viewModel.ConnectStatusText);

        viewModel.FeishuStatusText = string.Empty;
        viewModel.GitLabStatusText = "GitLab ready";
        Assert.Equal("GitLab ready", viewModel.ConnectStatusText);

        viewModel.BaselineTitle = "Baseline BL-1";
        viewModel.ExportTitle = "4 formats exported";
        Assert.Equal("Baseline BL-1 · 4 formats exported", viewModel.DeliverStatusText);
    }

    [AvaloniaFact]
    public async Task Authoring_commands_reveal_the_collapsed_delivery_section()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        Assert.False(viewModel.IsDeliverExpanded);

        viewModel.ShowItemTemplateCommand.Execute(null);

        Assert.True(viewModel.IsItemTemplate);
        Assert.True(viewModel.IsDeliverExpanded);

        viewModel.CancelAuthoringCommand.Execute(null);
        viewModel.IsDeliverExpanded = false;
        viewModel.ShowDocumentTemplateCommand.Execute(null);

        Assert.True(viewModel.IsDocumentTemplate);
        Assert.True(viewModel.IsDeliverExpanded);
    }

    [AvaloniaFact]
    public async Task A_document_created_from_the_template_shows_up_in_the_processes_tree()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        Assert.DoesNotContain(viewModel.Groups, group => group.Name == "Documents");

        viewModel.ShowDocumentTemplateCommand.Execute(null);
        viewModel.TemplateTitle = "Review record";
        await viewModel.CreateFromTemplateCommand.ExecuteAsync(null);

        var created = Assert.IsType<string>(viewModel.SelectedDocument?.Id);
        var row = Assert.Single(viewModel.Groups.SelectMany(group => group.Documents), item => item.Id == created);

        // The doc takes the module of the selection it was created in, not a bucket of its own.
        var owner = viewModel.Groups.First(group => group.Documents.Contains(row));
        Assert.NotEqual("Documents", owner.Name);
        Assert.Equal("SYS.1  (2)", owner.Header);

        // The row the maintainer could not find is also the row that just got created.
        Assert.True(row.IsSelected);

        viewModel.ShowDocumentTemplateCommand.Execute(null);
        viewModel.TemplateTitle = "Second record";
        await viewModel.CreateFromTemplateCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.Groups.SelectMany(group => group.Documents).Count());
        row.SelectCommand.Execute(null);

        Assert.Equal(created, viewModel.SelectedDocument?.Id);
        Assert.True(row.IsSelected);
    }

    [AvaloniaFact]
    public async Task Signing_an_approval_turns_a_declared_approval_into_a_verifiable_one()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        viewModel.ShowDocumentTemplateCommand.Execute(null);
        viewModel.TemplateTitle = "Review record";
        await viewModel.CreateFromTemplateCommand.ExecuteAsync(null);

        Assert.Equal("Not signed", viewModel.SignatureStatusText);

        viewModel.LifecycleActor = "张工";
        await viewModel.SignApprovalCommand.ExecuteAsync(null);

        Assert.StartsWith("Signed by 张工", viewModel.SignatureStatusText);
        Assert.True(File.Exists(Path.Combine(temp.Root, ".polypane", "trace", "keys", "local.pem")));

        // Editing the signed content must surface, not silently keep the old "signed" claim.
        var path = viewModel.SelectedDocument!.Document.Source.FilePath;
        await File.AppendAllTextAsync(path, "\nOne more line.\n");
        await viewModel.ScanAsync(temp.Root);

        Assert.Equal("Signed content changed after approval", viewModel.SignatureStatusText);
    }

    /// <summary>
    /// A requirement can be complete and linked and still be unconfirmed, so the selected-item panel
    /// says which of the five states holds instead of leaving the reader to infer it.
    /// </summary>
    [AvaloniaFact]
    public async Task A_selected_requirement_states_whether_its_confirmation_can_be_verified()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);

        var store = new TraceApprovalStore(temp.Root);
        using var key = store.CreateLocalKey("张工");
        var confirmed = await new ReqGenConfirmService(temp.Root, "张工").ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = new ReqGenSlots
            {
                Id = "SYSR-900",
                Kind = TraceNodeKind.SystemRequirement,
                Title = "车门在车辆行驶时闭锁",
                Description = "车身控制器在车速高于 5 km/h 时闭锁全车门。",
                Acceptance = ["四个车门在触发后 200 ms 内报告闭锁。"],
                Verification = "test",
                Process = "SYS.2",
                Owner = "zhang"
            },
            Model = "manual",
            Turn = 1
        });
        Assert.Equal(TraceSignatureStatus.Verified, confirmed.SignatureStatus);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        viewModel.TableRows.First(item => item.Id == "SYSR-900").SelectCommand.Execute(null);
        Assert.True(viewModel.HasRequirementConfirmation);
        await viewModel.VerifyRequirementConfirmationCommand.ExecuteAsync(null);
        Assert.Contains("Signed by 张工", viewModel.RequirementConfirmationStatus, StringComparison.Ordinal);
        Assert.Contains("verified", viewModel.RequirementConfirmationDetail, StringComparison.Ordinal);

        // Architecture is not a requirement; the block must not claim otherwise.
        viewModel.TableRows.First(item => item.Id == "SYS3-001").SelectCommand.Execute(null);
        Assert.False(viewModel.HasRequirementConfirmation);

        // A requirement with no record reports the absence rather than an empty status line.
        viewModel.TableRows.First(item => item.Id == "SYS2-001").SelectCommand.Execute(null);
        await viewModel.VerifyRequirementConfirmationCommand.ExecuteAsync(null);
        Assert.Contains("No confirmation record", viewModel.RequirementConfirmationStatus, StringComparison.Ordinal);
    }

    /// <summary>
    /// Re-confirmation reads the text that is on disk and hands it to the review panel with the hash of
    /// those exact bytes, so the panel can refuse a file that changes before the reviewer accepts.
    /// </summary>
    [AvaloniaFact]
    public async Task Re_confirming_reads_the_file_and_passes_the_bytes_it_reviewed()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var store = new TraceApprovalStore(temp.Root);
        using var key = store.CreateLocalKey("张工");
        await new ReqGenConfirmService(temp.Root, "张工").ConfirmAsync(new ReqGenConfirmRequest
        {
            Slots = new ReqGenSlots
            {
                Id = "SYSR-901",
                Kind = TraceNodeKind.SystemRequirement,
                Title = "车门在车辆行驶时闭锁",
                Description = "车身控制器在车速高于 5 km/h 时闭锁全车门。",
                Acceptance = ["四个车门在触发后 200 ms 内报告闭锁。"],
                Verification = "test",
                Process = "SYS.2",
                Owner = "zhang"
            },
            Turn = 1
        });

        ReqGenSlots? reviewed = null;
        var reviewedHash = string.Empty;
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            requirementReconfirm: (_, _, slots, documentHash) =>
            {
                reviewed = slots;
                reviewedHash = documentHash;
                return Task.FromResult<ReqGenConfirmResult?>(null);
            });
        await viewModel.ScanAsync(temp.Root);

        var path = Path.Combine(temp.Root, "requirements", "sys.2", "SYSR-901.md");
        await File.AppendAllTextAsync(path, "\nThe doors may also lock at 3 km/h.\n");

        viewModel.TableRows.First(item => item.Id == "SYSR-901").SelectCommand.Execute(null);
        Assert.True(viewModel.ReconfirmRequirementCommand.CanExecute(null));
        await viewModel.ReconfirmRequirementCommand.ExecuteAsync(null);

        // Selecting the item also shows what changed since the confirmed version.
        viewModel.TableRows.First(item => item.Id == "SYSR-901").SelectCommand.Execute(null);
        await viewModel.VerifyRequirementConfirmationCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasRequirementConfirmationDiff);
        Assert.Contains("3 km/h", viewModel.RequirementConfirmationDiff, StringComparison.Ordinal);

        Assert.NotNull(reviewed);
        Assert.Equal("SYSR-901", reviewed!.Id);
        Assert.Equal("zhang", reviewed.Owner);
        Assert.Equal(ReqGenWriter.DocumentHashOfFile(path), reviewedHash);

        // Architecture is not a requirement, so there is nothing to re-confirm.
        viewModel.TableRows.First(item => item.Id == "SYS3-001").SelectCommand.Execute(null);
        Assert.False(viewModel.ReconfirmRequirementCommand.CanExecute(null));
    }

    [AvaloniaFact]
    public async Task A_document_filed_under_a_module_is_listed_inside_that_module()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "documents", "sys.1"));
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "documents", "sys.1", "DOC-SYS1-001.md"),
            """
            ```polypane-doc
            {"id":"DOC-SYS1-001","title":"Plan","version":"v1.0","status":"Draft","owner":"qa"}
            ```
            """);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        var module = Assert.Single(viewModel.Groups, group => group.Name == "SYS.1");
        var row = Assert.Single(module.Documents);
        Assert.Equal("DOC-SYS1-001", row.Id);

        // Nothing is left for a separate bucket: the module already is the bucket.
        Assert.DoesNotContain(viewModel.Groups, group => group.Name == "Documents");
    }

    [AvaloniaFact]
    public async Task Documents_and_items_share_one_rail_inside_a_module()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "documents", "sys.1"));
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "documents", "sys.1", "DOC-SYS1-001.md"),
            """
            ```polypane-doc
            {"id":"DOC-SYS1-001","title":"Plan","version":"v1.0","status":"Draft","owner":"qa"}
            ```
            """);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        var module = Assert.Single(viewModel.Groups, group => group.Name == "SYS.1");
        var item = Assert.Single(module.Nodes);

        // The item's rail has to keep going, because a document hangs below it.
        Assert.False(item.IsLastInGroup);
        Assert.True(Assert.Single(module.Documents).IsLastInGroup);

        // A module without documents still ends its rail at its own last item.
        var neighbour = Assert.Single(viewModel.Groups, group => group.Name == "SYS.2");
        Assert.Empty(neighbour.Documents);
        Assert.True(Assert.Single(neighbour.Nodes).IsLastInGroup);
    }

    [AvaloniaFact]
    public async Task A_typed_file_name_still_lands_in_the_module_folder()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        viewModel.ShowDocumentTemplateCommand.Execute(null);
        viewModel.TemplateTitle = "Notes";
        viewModel.TemplatePath = "my-notes.txt";
        await viewModel.CreateFromTemplateCommand.ExecuteAsync(null);

        // The module decides the folder; the typed name only decides the file name, and the
        // extension is normalized to Markdown because anything else would never be scanned.
        Assert.True(
            File.Exists(Path.Combine(temp.Root, "documents", "sys.1", "my-notes.md")),
            string.Join(" · ", Directory.EnumerateFiles(temp.Root, "*.md", SearchOption.AllDirectories)));
    }

    [AvaloniaFact]
    public async Task A_row_menu_offers_the_actions_that_belong_to_that_row()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "documents", "sys.1"));
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "documents", "sys.1", "DOC-SYS1-001.md"),
            """
            ```polypane-doc
            {"id":"DOC-SYS1-001","title":"Plan","version":"v1.0","status":"Draft","owner":"qa"}
            ```
            """);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        var copied = new List<string>();
        viewModel.CopyText = text =>
        {
            copied.Add(text);
            return Task.CompletedTask;
        };
        await viewModel.ScanAsync(temp.Root);

        var node = viewModel.Groups.SelectMany(group => group.Nodes).First();
        Assert.NotNull(node.Menu);
        Assert.True(node.Menu!.CanDelete);
        await node.Menu.CopyIdCommand.ExecuteAsync(null);
        await node.Menu.CopyPathCommand.ExecuteAsync(null);
        Assert.Equal([node.Id, node.SourcePath], copied);

        // A document row owns its own file, so it offers delete as well; no dead entries.
        var document = viewModel.Groups.SelectMany(group => group.Documents).First();
        Assert.True(document.Menu!.CanDelete);
        Assert.NotNull(document.Menu.DeleteCommand);
        await document.Menu.CopyIdCommand.ExecuteAsync(null);
        Assert.Equal(document.Id, copied[^1]);
    }

    [AvaloniaFact]
    public async Task Deleting_a_document_removes_its_file_and_its_row()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var folder = Path.Combine(temp.Root, "documents", "sys.1");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "DOC-SYS1-001.md");
        await File.WriteAllTextAsync(
            path,
            """
            ```polypane-doc
            {"id":"DOC-SYS1-001","title":"Plan","version":"v1.0","status":"Draft","owner":"qa"}
            ```
            """);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        var document = viewModel.Groups.SelectMany(group => group.Documents).First();
        Assert.Equal(path, document.SourcePath);

        await document.Menu!.DeleteCommand!.ExecuteAsync(null);

        // Deleting a document means deleting its file; a document row has nothing else to strip.
        Assert.False(File.Exists(path));
        Assert.DoesNotContain(
            viewModel.Groups.SelectMany(group => group.Documents),
            row => row.Id == "DOC-SYS1-001");
    }

    [AvaloniaFact]
    public async Task V_model_controls_are_wired_in_the_views()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var scroll = Assert.Single(
                view.GetVisualDescendants().OfType<ScrollViewer>(),
                control => control.Name == "VModelScrollViewer");
            Assert.Equal(ScrollBarVisibility.Auto, scroll.HorizontalScrollBarVisibility);

            var zoomIn = Assert.Single(
                view.GetVisualDescendants().OfType<Button>(),
                control => control.Name == "VModelZoomInButton");
            var zoomOut = Assert.Single(
                view.GetVisualDescendants().OfType<Button>(),
                control => control.Name == "VModelZoomOutButton");
            var reset = Assert.Single(
                view.GetVisualDescendants().OfType<Button>(),
                control => control.Name == "VModelResetZoomButton");
            var fold = Assert.Single(
                view.GetVisualDescendants().OfType<Button>(),
                control => control.Name == "VModelFoldButton");

            zoomIn.Command!.Execute(null);
            Assert.Equal(1.1, viewModel.VModel.VModelZoom, 3);
            zoomOut.Command!.Execute(null);
            Assert.Equal(1, viewModel.VModel.VModelZoom, 3);
            zoomIn.Command.Execute(null);
            reset.Command!.Execute(null);
            Assert.Equal(1, viewModel.VModel.VModelZoom, 3);

            fold.Command!.Execute(null);
            Assert.True(viewModel.VModel.IsVModelFolded);
        }
        finally
        {
            window.Close();
        }
    }

    /// <summary>
    /// XAML smoke only: the view must construct, attach and show without throwing.
    /// This environment performs no real layout pass (every ScrollViewer reports a zero
    /// extent and viewport), so it cannot prove anything about visual size. Layout and
    /// sizing claims must be verified on a machine with a real display.
    /// </summary>
    [AvaloniaFact]
    public async Task Document_lifecycle_diff_draft_and_skeleton_commands_work()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        var docPath = Path.Combine(temp.Root, "docs", "doc.md");
        await File.WriteAllTextAsync(docPath, """
            # Controlled document

            ```polypane-doc
            {"id":"DOC-1","version":"1.0","status":"Draft","owner":"owner","processes":["SUP.9"],"evidenceType":"problem-record"}
            ```
            """);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        Assert.True(viewModel.HasSelectedDocument);
        Assert.Equal("DOC-1", viewModel.SelectedDocument!.Id);

        viewModel.LifecycleActor = "author";
        await viewModel.ApplyDocumentTransitionCommand.ExecuteAsync("SubmitForReview");
        Assert.Equal(SupDocumentStatus.InReview, DocumentStatusAssertions.StatusOf(viewModel, "DOC-1"));

        viewModel.LifecycleActor = "lead";
        viewModel.LifecycleApprovalId = "APR-1";
        viewModel.LifecycleApprovedAt = "2026-12-27T10:00:00Z";
        await viewModel.ApplyDocumentTransitionCommand.ExecuteAsync("Approve");
        var approved = viewModel.Documents.Single(item => item.Id == "DOC-1").Document;
        Assert.Equal(SupDocumentStatus.Approved, approved.Status);
        Assert.Equal("lead", approved.ApprovedBy);
        Assert.Contains("APR-1", await File.ReadAllTextAsync(docPath), StringComparison.Ordinal);

        var scan = await new MarkdownTraceScanner().ScanAsync(temp.Root);
        var graph = TraceGraphBuilder.Build(scan);
        var documents = (await new SupDocumentScanner().ScanAsync(temp.Root)).Documents;
        var freeze = await new TraceBaselineStore(temp.Root).FreezeAsync(
            graph,
            scan.Revision,
            new DateTimeOffset(2026, 12, 27, 11, 0, 0, TimeSpan.Zero),
            documents);
        Assert.True(freeze.Frozen);
        await viewModel.ScanAsync(temp.Root);

        await File.AppendAllTextAsync(docPath, "\nExtra note after the freeze.\n");
        await viewModel.LoadDocumentDiffCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasDocumentDiff);
        Assert.Contains("+ docs/doc.md:", viewModel.DocumentDiffText, StringComparison.Ordinal);

        await viewModel.CreateDocumentDraftCommand.ExecuteAsync(null);
        var draft = viewModel.SelectedDocument!;
        Assert.EndsWith("-DRAFT", draft.Id, StringComparison.Ordinal);
        Assert.Equal(SupDocumentStatus.Draft, draft.Document.Status);
        Assert.Equal("DOC-1", draft.Document.Supersedes);
        Assert.Contains("supersedes DOC-1", viewModel.DocumentLifecycleMessage, StringComparison.OrdinalIgnoreCase);

        viewModel.SelectedEvidenceTemplate = viewModel.EvidenceTemplateOptions
            .Single(option => option.Id == "risk-register");
        viewModel.EvidenceDraftId = "RISK-1";
        await viewModel.CreateEvidenceSkeletonCommand.ExecuteAsync(null);
        var risk = viewModel.Documents.Single(item => item.Id == "RISK-1").Document;
        Assert.Equal(SupDocumentStatus.Draft, risk.Status);
        Assert.Equal(["MAN.5"], risk.Processes);
        Assert.Equal("risk-register", risk.EvidenceType);
        Assert.True(File.Exists(Path.Combine(temp.Root, "docs", "02-risk-register.md")));
    }

    [AvaloniaFact]
    public async Task Evidence_mode_lists_catalog_slots_and_filters()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "docs", "plan.md"), """
            # Project plan

            ```polypane-doc
            {"id":"MAN3-PLAN","version":"1.0","status":"Approved","owner":"pm","approvedBy":"lead","processes":["MAN.3"],"evidenceType":"project-plan"}
            ```
            """);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        Assert.Equal(23, viewModel.ProcessEvidence.Count);
        var plan = Assert.Single(viewModel.ProcessEvidence, row => row.Entry.SlotId == "MAN.3-PLAN");
        Assert.True(plan.IsAvailable);
        Assert.True(plan.HasSource);
        Assert.Contains(Aspice31EvidenceCatalog.CatalogVersion, viewModel.EvidenceSummaryText, StringComparison.Ordinal);

        viewModel.AssuranceView = AssuranceViewMode.Evidence;
        Assert.True(viewModel.IsEvidenceSelected);
        Assert.False(viewModel.ShowAssessmentViews);
        Assert.True(viewModel.HasEvidenceFirstGap);

        viewModel.SelectedEvidenceState = "Missing";
        Assert.NotEmpty(viewModel.ProcessEvidence);
        Assert.All(viewModel.ProcessEvidence, row => Assert.Equal("Missing", row.State));

        viewModel.SelectedEvidenceArea = "Management/Support";
        Assert.All(viewModel.ProcessEvidence, row => Assert.Equal("Management/Support", row.Entry.Area));

        viewModel.SelectedEvidenceState = "All states";
        Assert.Equal(23, viewModel.ProcessEvidence.Count);

        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Item_and_doc_buttons_show_the_authoring_card_at_the_top_of_the_right_column()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var card = view.FindControl<Border>("AuthoringPanel");
            Assert.NotNull(card);
            Assert.False(card.IsVisible);

            var column = Assert.IsType<ScrollViewer>(
                Assert.IsType<StackPanel>(card.Parent).Parent);
            Assert.Equal(2, Grid.GetColumn(column));
            Assert.Same(card, Assert.IsType<StackPanel>(card.Parent).Children[0]);
            Assert.DoesNotContain(
                card,
                view.GetVisualDescendants().OfType<Expander>()
                    .SelectMany(expander => expander.GetVisualDescendants()));

            viewModel.ShowItemTemplateCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(viewModel.IsItemTemplate);
            Assert.True(card.IsVisible);
            Assert.True(viewModel.IsDeliverExpanded);

            viewModel.ShowDocumentTemplateCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(viewModel.IsDocumentTemplate);
            Assert.True(card.IsVisible);

            viewModel.CancelAuthoringCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.False(card.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Explorer_view_constructs_and_shows_headlessly()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.IsVisible);
            Assert.Contains(view.GetVisualDescendants(), visual => visual is ScrollViewer);
            Assert.Contains(view.GetVisualDescendants(), visual => visual is GridSplitter);

            viewModel.SetAssuranceViewCommand.Execute("Galaxy");
            Dispatcher.UIThread.RunJobs();

            Assert.Contains(
                view.GetVisualDescendants().OfType<ItemsControl>(),
                items => ReferenceEquals(items.ItemsSource, viewModel.VModel.GalaxyClusters));
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task The_pin_button_and_edge_tab_are_wired_to_the_panel()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            viewModel.HasAi = true;
            viewModel.IsAiPanelOpen = false;
            Dispatcher.UIThread.RunJobs();

            var tab = view.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "AiEdgeTab");
            Assert.True(tab.IsVisible);
            Assert.Same(viewModel.ShowAiPanelCommand, tab.Command);

            viewModel.IsAiPanelOpen = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(tab.IsVisible);

            var pin = view.GetVisualDescendants().OfType<ToggleButton>().Single(button => button.Name == "AiPinToggle");
            pin.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.True(viewModel.IsAiPinned);

            pin.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(viewModel.IsAiPinned);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void V_model_zoom_scales_display_without_changing_station_layout()
    {
        var viewModel = new VModelViewModel(_ => { });
        viewModel.Update(TraceAssurance.Assess(TraceGraph.Empty), TraceGraph.Empty, [], null, []);
        viewModel.SetViewport(560);
        var originalPositions = viewModel.Stations
            .Select(station => (station.Process, station.X, station.Y))
            .ToArray();

        Assert.Equal(900, viewModel.VCanvasWidth, 3);
        Assert.Equal(1, viewModel.VModelZoom, 3);
        Assert.Equal(900, viewModel.VCanvasDisplayWidth, 3);
        Assert.Equal(440, viewModel.VCanvasDisplayHeight, 3);

        viewModel.ZoomVModelInCommand.Execute(null);

        Assert.Equal(1.1, viewModel.VModelZoom, 3);
        Assert.Equal("110%", viewModel.VModelZoomText);
        Assert.Equal(900, viewModel.VCanvasWidth, 3);
        Assert.Equal(990, viewModel.VCanvasDisplayWidth, 3);
        Assert.Equal(484, viewModel.VCanvasDisplayHeight, 3);
        Assert.Equal(originalPositions, viewModel.Stations
            .Select(station => (station.Process, station.X, station.Y))
            .ToArray());

        viewModel.ZoomVModelOutCommand.Execute(null);
        Assert.Equal(1, viewModel.VModelZoom, 3);

        viewModel.ResetVModelZoomCommand.Execute(null);
        Assert.Equal(1, viewModel.VModelZoom, 3);
        Assert.Equal("100%", viewModel.VModelZoomText);
    }

    [AvaloniaFact]
    public void V_model_zoom_is_clamped_to_the_accepted_range()
    {
        var viewModel = new VModelViewModel(_ => { });

        viewModel.SetVModelZoom(0.01);
        Assert.Equal(0.5, viewModel.VModelZoom, 3);

        viewModel.SetVModelZoom(3);
        Assert.Equal(2, viewModel.VModelZoom, 3);
    }

    [AvaloniaFact]
    public void Fold_hides_the_v_canvas_and_toolbar_without_resetting_zoom()
    {
        var viewModel = new VModelViewModel(_ => { });
        viewModel.Update(TraceAssurance.Assess(TraceGraph.Empty), TraceGraph.Empty, [], null, []);
        viewModel.SetVModelZoom(1.1);

        Assert.False(viewModel.IsVModelFolded);
        Assert.True(viewModel.ShowVCanvas);
        Assert.True(viewModel.ShowVToolbar);
        Assert.False(viewModel.ShowFoldedSummary);
        Assert.Equal("Fold", viewModel.VModelFoldButtonText);

        viewModel.ToggleVModelFoldCommand.Execute(null);

        Assert.True(viewModel.IsVModelFolded);
        Assert.False(viewModel.ShowVCanvas);
        Assert.False(viewModel.ShowVToolbar);
        Assert.True(viewModel.ShowFoldedSummary);
        Assert.Equal("Unfold", viewModel.VModelFoldButtonText);
        Assert.Equal(1.1, viewModel.VModelZoom, 3);
        Assert.Contains("11 stations", viewModel.VModelFoldedSummary, StringComparison.Ordinal);
        Assert.Contains("5 verification pairs", viewModel.VModelFoldedSummary, StringComparison.Ordinal);

        viewModel.ToggleVModelFoldCommand.Execute(null);

        Assert.False(viewModel.IsVModelFolded);
        Assert.True(viewModel.ShowVCanvas);
        Assert.True(viewModel.ShowVToolbar);
        Assert.Equal(1.1, viewModel.VModelZoom, 3);
    }

    [AvaloniaFact]
    public void Narrow_viewport_keeps_the_v_canvas_visible()
    {
        var viewModel = new VModelViewModel(_ => { });

        viewModel.SetViewport(560);

        Assert.True(viewModel.ShowVCanvas);
    }

    [AvaloniaFact]
    public void Split_ratio_is_clamped_and_defaults_to_the_left_column_share()
    {
        var viewModel = new TraceExplorerViewModel(
            () => string.Empty,
            _ => Task.CompletedTask,
            _ => { });

        Assert.Equal(0.38, viewModel.SplitRatio, 3);

        viewModel.SplitRatio = 0.5;
        Assert.Equal(0.5, viewModel.SplitRatio, 3);

        viewModel.SplitRatio = 0.05;
        Assert.Equal(0.29, viewModel.SplitRatio, 3);

        viewModel.SplitRatio = 0.95;
        Assert.Equal(0.76, viewModel.SplitRatio, 3);

        viewModel.SplitRatio = double.NaN;
        Assert.Equal(0.38, viewModel.SplitRatio, 3);
    }

    [AvaloniaFact]
    public async Task Ai_draft_fills_the_body_and_waits_for_explicit_create()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var assistant = new FakeAiAssistant();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: (_, _) => Task.FromResult<IAiAssistant?>(assistant));
        await viewModel.ScanAsync(temp.Root);
        viewModel.ShowItemTemplateCommand.Execute(null);

        // The card prefills the kind and the module from the selection now; this test is about
        // the AI draft, so pin the pair it writes to.
        viewModel.SelectedTemplateKind =
            viewModel.TemplateKinds.First(option => option.Kind == TraceNodeKind.SystemRequirement);
        viewModel.SelectedTemplateProcess = "SYS.2";
        viewModel.TemplateId = "SYSR-900";
        viewModel.TemplateTitle = "AI assisted requirement";
        viewModel.TemplateBody = "Keep this intent.";
        var expectedPath = Path.Combine(temp.Root, "requirements", "sys.2", "SYSR-900.md");

        Assert.True(viewModel.HasAi);
        await viewModel.AiDraftCommand.ExecuteAsync(null);

        Assert.Equal("## AI draft\n\nThe system shall stop safely.", viewModel.TemplateBody);
        Assert.Equal("SYSR-900", assistant.LastDraftRequest?.Id);
        Assert.Equal("Keep this intent.", assistant.LastDraftRequest?.ExistingBody);
        Assert.False(File.Exists(expectedPath));
        Assert.Contains("No file written", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
        var audit = Assert.Single(await new TraceAuditLog(temp.Root).ReadAsync());
        Assert.Equal(TraceAuditActions.AiDraft, audit.Action);
        Assert.Equal("SYSR-900", audit.Target);
        Assert.Contains(assistant.DraftResult.Model, audit.Detail, StringComparison.Ordinal);
        Assert.Contains(assistant.DraftResult.ContentHash, audit.Detail, StringComparison.Ordinal);

        await viewModel.CreateFromTemplateCommand.ExecuteAsync(null);

        Assert.True(File.Exists(expectedPath));
        var markdown = await File.ReadAllTextAsync(expectedPath);
        Assert.Contains("## AI draft", markdown, StringComparison.Ordinal);
        var declarations = (await new MarkdownTraceScanner().ScanAsync(temp.Root)).Declarations;
        Assert.Equal(
            "draft",
            declarations.Single(declaration => declaration.Id == "SYSR-900").GetAttribute(TraceAttributeNames.Status));
    }

    [AvaloniaFact]
    public async Task Ai_review_is_advisory_and_does_not_modify_the_document()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        var path = Path.Combine(temp.Root, "docs", "srs.md");
        await File.WriteAllTextAsync(path, """
            # Software requirements

            The trigger is unclear.

            ```polypane-doc
            {"id":"DOC-SRS","title":"Software requirements","version":"0.1.0","status":"Draft","links":["SYS2-001"]}
            ```
            """);
        var original = await File.ReadAllTextAsync(path);
        var assistant = new FakeAiAssistant();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: (_, _) => Task.FromResult<IAiAssistant?>(assistant));
        await viewModel.ScanAsync(temp.Root);
        var baselineTitle = viewModel.BaselineTitle;

        await viewModel.AiReviewCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasAiReview);
        Assert.Contains("advisory", viewModel.AiReviewSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("docs/srs.md:3", viewModel.AiReviewText, StringComparison.Ordinal);
        Assert.Contains("The trigger is ambiguous.", viewModel.AiReviewText, StringComparison.Ordinal);
        Assert.Contains("Suggestion: Name the triggering event.", viewModel.AiReviewText, StringComparison.Ordinal);
        Assert.Contains("No changes were written", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Equal(SupDocumentStatus.Draft, DocumentStatusAssertions.StatusOf(viewModel, "DOC-SRS"));
        Assert.Equal(baselineTitle, viewModel.BaselineTitle);
        Assert.Equal("DOC-SRS", assistant.LastReviewRequest?.DocumentId);
        Assert.Equal(original, assistant.LastReviewRequest?.Markdown);
        var audit = Assert.Single(await new TraceAuditLog(temp.Root).ReadAsync());
        Assert.Equal(TraceAuditActions.AiReview, audit.Action);
        Assert.Contains(assistant.ReviewResult.Model, audit.Detail, StringComparison.Ordinal);
        Assert.Contains(assistant.ReviewResult.ContentHash, audit.Detail, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Ai_quick_entries_stay_visible_without_config_and_ask_for_the_settings()
    {
        using var temp = new TempDirectory();
        using var secrets = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "docs", "doc.md"), """
            ```polypane-doc
            {"id":"DOC-1","version":"1.0","status":"Draft"}
            ```
            """);
        var drafts = new List<AiSettingsDraft>();
        var keyStore = new EncryptedAiKeyStore(temp.Root, Path.Combine(secrets.Root, "ai-key"));
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: async (root, cancellationToken) =>
                await AiProjectConfigStore.LoadAsync(root, cancellationToken) is null
                    ? null
                    : new FakeAiAssistant(),
            configureAi: draft =>
            {
                drafts.Add(draft);
                return Task.FromResult<AiSettingsDraft?>(new AiSettingsDraft
                {
                    BaseUrl = "https://ai.example/v1",
                    Model = "review-model",
                    ApiKey = "sk-quick-entry"
                });
            },
            aiKeyStoreFactory: _ => keyStore);
        await viewModel.ScanAsync(temp.Root);
        viewModel.ShowItemTemplateCommand.Execute(null);
        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            Assert.False(viewModel.HasAi);
            var draft = view.FindControl<Button>("AiDraftButton");
            var review = view.FindControl<Button>("AiReviewButton");
            Assert.NotNull(draft);
            Assert.NotNull(review);
            Assert.True(draft.IsVisible);
            Assert.True(review.IsVisible);
            Assert.Same(viewModel.AiDraftCommand, draft.Command);
            Assert.Same(viewModel.AiReviewCommand, review.Command);
            Assert.True(view.FindControl<Button>("AiAskButton")!.IsVisible);
            Assert.True(view.FindControl<Button>("AiProposeButton")!.IsVisible);
        }
        finally
        {
            window.Close();
        }

        viewModel.TemplateId = "SYSR-901";
        await viewModel.AiDraftCommand.ExecuteAsync(null);

        Assert.Single(drafts);
        Assert.True(viewModel.HasAi);
        Assert.Equal("sk-quick-entry", await keyStore.GetKeyAsync());
        Assert.NotEqual(string.Empty, viewModel.TemplateBody);
        Assert.Contains("No file written", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Ai_panel_opens_with_the_selected_document_in_context()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "docs", "srs.md"), AiDocument);
        var assistant = new FakeAiAssistant();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: (_, _) => Task.FromResult<IAiAssistant?>(assistant));
        await viewModel.ScanAsync(temp.Root);

        viewModel.ShowAiPanelCommand.Execute(null);
        Assert.True(viewModel.IsAiPanelOpen);
        Assert.Contains("@DOC-SRS", viewModel.AiContextLabels);

        viewModel.AiPrompt = "Where is the timing requirement?";
        await viewModel.SendAiPromptCommand.ExecuteAsync(null);

        Assert.Equal(2, viewModel.AiMessages.Count);
        Assert.Contains("docs/srs.md:3", viewModel.AiMessages[1].Text, StringComparison.Ordinal);
        Assert.Equal("Where is the timing requirement?", assistant.LastChatRequest?.Question);
        var context = Assert.Single(assistant.LastChatRequest!.Context.Documents);
        Assert.Equal("DOC-SRS", context.Id);
        Assert.Contains("No file was written", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
        var audit = Assert.Single(await new TraceAuditLog(temp.Root).ReadAsync());
        Assert.Equal(TraceAuditActions.AiChat, audit.Action);
    }

    [AvaloniaFact]
    public async Task Ai_entry_stays_visible_and_explains_missing_configuration()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var entry = view.FindControl<Button>("AiEntryButton");
            Assert.NotNull(entry);
            Assert.True(entry.IsVisible);
            Assert.Same(viewModel.ShowAiPanelCommand, entry.Command);
            Assert.False(viewModel.CanSendAi);

            viewModel.ShowAiPanelCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(viewModel.IsAiPanelOpen);
            Assert.False(viewModel.HasAi);
            Assert.Contains("ai.json", viewModel.AiConfigError, StringComparison.OrdinalIgnoreCase);
            var setup = view.FindControl<Border>("AiSetupPanel");
            Assert.NotNull(setup);
            Assert.True(setup.IsVisible);
            var configure = view.FindControl<Button>("AiConfigureButton");
            Assert.NotNull(configure);
            Assert.Same(viewModel.ConfigureAiCommand, configure.Command);
            Assert.True(configure.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Recheck_asks_for_the_ai_settings_and_stores_the_key_encrypted()
    {
        using var temp = new TempDirectory();
        using var secrets = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var drafts = new List<AiSettingsDraft>();
        var keyStore = new EncryptedAiKeyStore(temp.Root, Path.Combine(secrets.Root, "ai-key"));
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: (_, _) => Task.FromResult<IAiAssistant?>(new FakeAiAssistant()),
            configureAi: draft =>
            {
                drafts.Add(draft);
                return Task.FromResult<AiSettingsDraft?>(new AiSettingsDraft
                {
                    BaseUrl = "https://ai.example/v1",
                    Model = "review-model",
                    ApiKey = "sk-dialog-secret"
                });
            },
            aiKeyStoreFactory: _ => keyStore);
        await viewModel.ScanAsync(temp.Root);
        var jsonPath = AiProjectConfigStore.GetConfigPath(temp.Root);
        Assert.False(File.Exists(jsonPath));

        await viewModel.RecheckAiCommand.ExecuteAsync(null);

        var prompt = Assert.Single(drafts);
        Assert.Equal(string.Empty, prompt.BaseUrl);
        Assert.False(prompt.HasStoredKey);
        Assert.True(viewModel.HasAi);
        Assert.True(viewModel.HasAiKey);
        Assert.Contains("configured", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
        var json = await File.ReadAllTextAsync(jsonPath);
        Assert.Contains("review-model", json, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-dialog-secret", json, StringComparison.Ordinal);
        Assert.DoesNotContain("sk-dialog-secret", viewModel.AiStatusText, StringComparison.Ordinal);
        Assert.Equal("sk-dialog-secret", await keyStore.GetKeyAsync());
    }

    [AvaloniaFact]
    public async Task Recheck_writes_nothing_when_the_ai_settings_are_cancelled()
    {
        using var temp = new TempDirectory();
        using var secrets = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var keyStore = new EncryptedAiKeyStore(temp.Root, Path.Combine(secrets.Root, "ai-key"));
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            configureAi: _ => Task.FromResult<AiSettingsDraft?>(null),
            aiKeyStoreFactory: _ => keyStore);
        await viewModel.ScanAsync(temp.Root);

        await viewModel.RecheckAiCommand.ExecuteAsync(null);

        Assert.False(viewModel.HasAi);
        Assert.False(viewModel.HasAiKey);
        Assert.Contains("not available", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(AiProjectConfigStore.GetConfigPath(temp.Root)));
        Assert.False(File.Exists(keyStore.FilePath));
    }

    [AvaloniaFact]
    public async Task Recheck_skips_the_dialog_when_the_endpoint_and_key_are_stored()
    {
        using var temp = new TempDirectory();
        using var secrets = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        await AiProjectConfigStore.SaveAsync(temp.Root, new AiProjectConfig
        {
            BaseUrl = "https://ai.example/v1",
            Model = "review-model"
        });
        var keyStore = new EncryptedAiKeyStore(temp.Root, Path.Combine(secrets.Root, "ai-key"));
        await keyStore.SetKeyAsync("sk-kept");
        var asked = false;
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            configureAi: _ =>
            {
                asked = true;
                return Task.FromResult<AiSettingsDraft?>(null);
            },
            aiKeyStoreFactory: _ => keyStore);
        await viewModel.ScanAsync(temp.Root);

        await viewModel.RecheckAiCommand.ExecuteAsync(null);

        Assert.False(asked);
        Assert.True(viewModel.HasAi);
        Assert.True(viewModel.HasAiKey);
        Assert.Contains("AI is configured", viewModel.AiStatusText, StringComparison.Ordinal);
    }

    [AvaloniaFact]
    public async Task Sending_a_prompt_asks_for_the_key_instead_of_firing_a_401()
    {
        using var temp = new TempDirectory();
        using var secrets = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        await AiProjectConfigStore.SaveAsync(temp.Root, new AiProjectConfig
        {
            BaseUrl = "https://ai.example/v1",
            Model = "review-model"
        });
        var keyStore = new EncryptedAiKeyStore(temp.Root, Path.Combine(secrets.Root, "ai-key"));
        var asked = false;
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            configureAi: _ =>
            {
                asked = true;
                return Task.FromResult<AiSettingsDraft?>(null);
            },
            aiKeyStoreFactory: _ => keyStore);
        await viewModel.ScanAsync(temp.Root);
        Assert.True(viewModel.HasAi);
        Assert.False(viewModel.HasAiKey);

        await viewModel.SendAiPromptCommand.ExecuteAsync(null);

        Assert.True(asked);
        Assert.Contains("No API key", viewModel.AiStatusText, StringComparison.Ordinal);
        Assert.Empty(viewModel.AiMessages);
    }

    [AvaloniaFact]
    public async Task A_blocked_keychain_upgrade_is_surfaced_next_to_the_ai_status()
    {
        using var temp = new TempDirectory();
        using var secrets = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var legacyPath = Path.Combine(secrets.Root, "ai-key");
        var legacy = new EncryptedAiKeyStore(temp.Root, legacyPath);
        await legacy.SetKeyAsync("sk-from-the-old-file");
        var keychain = new KeychainAiKeyStore(new LockedBackend(), temp.Root, legacy);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiKeyStoreFactory: _ => keychain);

        await viewModel.ScanAsync(temp.Root);

        Assert.True(viewModel.HasAiKey);
        Assert.True(viewModel.HasAiStorageWarning);
        Assert.Contains("still in use", viewModel.AiStorageWarning, StringComparison.Ordinal);
        Assert.True(File.Exists(legacyPath));
    }

    [Fact]
    public void An_unpinned_panel_hides_once_focus_moves_away()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        viewModel.IsAiPanelOpen = true;

        viewModel.HideAiPanelOnBlur();

        Assert.False(viewModel.IsAiPanelOpen);
    }

    [Fact]
    public void A_pinned_panel_ignores_focus_loss()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        viewModel.IsAiPinned = true;
        viewModel.IsAiPanelOpen = true;

        viewModel.HideAiPanelOnBlur();

        Assert.True(viewModel.IsAiPanelOpen);
    }

    [Fact]
    public void A_panel_waiting_for_an_answer_ignores_focus_loss()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        viewModel.IsAiPanelOpen = true;
        viewModel.IsAiBusy = true;

        viewModel.HideAiPanelOnBlur();

        Assert.True(viewModel.IsAiPanelOpen);
    }

    [Fact]
    public void The_hint_explains_pin_busy_and_pending_states()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        Assert.Contains("Auto-hide on blur", viewModel.AiPanelHint, StringComparison.Ordinal);

        viewModel.IsAiHidePending = true;
        Assert.Contains("hiding", viewModel.AiPanelHint, StringComparison.Ordinal);

        viewModel.IsAiHidePending = false;
        viewModel.IsAiPinned = true;
        Assert.Contains("Pinned", viewModel.AiPanelHint, StringComparison.Ordinal);

        viewModel.IsAiPinned = false;
        viewModel.IsAiBusy = true;
        Assert.Contains("Request in flight", viewModel.AiPanelHint, StringComparison.Ordinal);
    }

    [Fact]
    public void Closing_the_panel_clears_a_pending_hide()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        viewModel.IsAiPanelOpen = true;
        viewModel.IsAiHidePending = true;

        viewModel.CloseAiPanelCommand.Execute(null);

        Assert.False(viewModel.IsAiPanelOpen);
        Assert.False(viewModel.IsAiHidePending);
    }

    [Fact]
    public void The_edge_tab_needs_a_closed_panel_and_a_configured_model()
    {
        using var temp = new TempDirectory();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        Assert.False(viewModel.IsAiEdgeTabVisible);

        viewModel.HasAi = true;
        Assert.True(viewModel.IsAiEdgeTabVisible);

        viewModel.IsAiPanelOpen = true;
        Assert.False(viewModel.IsAiEdgeTabVisible);

        var changed = new List<string>();
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName ?? string.Empty);
        viewModel.IsAiPanelOpen = false;

        Assert.Contains(nameof(TraceExplorerViewModel.IsAiEdgeTabVisible), changed);
    }

    [AvaloniaFact]
    public async Task New_items_prefill_the_identifier_and_the_file_of_the_selected_module()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.TableRows.First(row => row.Id == "STKH-001").SelectCommand.Execute(null);

        viewModel.ShowItemTemplateCommand.Execute(null);

        Assert.Equal("STKH-002", viewModel.TemplateId);
        Assert.Equal("SYS.1", viewModel.SelectedTemplateProcess);
        Assert.Equal(TraceNodeKind.StakeholderRequirement, viewModel.SelectedTemplateKind?.Kind);
        Assert.Equal("requirements/sys.1/STKH-002.md", viewModel.TemplatePath);
    }

    [AvaloniaFact]
    public async Task Switching_the_selection_moves_the_prefill_to_the_other_module()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        viewModel.TableRows.First(row => row.Id == "SYS2-001").SelectCommand.Execute(null);
        viewModel.ShowItemTemplateCommand.Execute(null);

        // The fixture spells its identifiers SYS2-001, so the next one keeps that spelling
        // instead of the SYSR convention.
        Assert.Equal("SYS2-002", viewModel.TemplateId);
        Assert.Equal("requirements/sys.2/SYS2-002.md", viewModel.TemplatePath);

        viewModel.CancelAuthoringCommand.Execute(null);
        viewModel.TableRows.First(row => row.Id == "SYS4-001").SelectCommand.Execute(null);
        viewModel.ShowItemTemplateCommand.Execute(null);

        Assert.Equal("SYS4-002", viewModel.TemplateId);
        Assert.Equal("requirements/sys.4/SYS4-002.md", viewModel.TemplatePath);
    }

    [AvaloniaFact]
    public async Task Deleting_the_selected_item_removes_its_block_from_the_markdown_file()
    {
        using var temp = new TempDirectory();
        var sourcePath = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(sourcePath, Requirements);
        var statuses = new List<string>();
        var asked = string.Empty;
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            statuses.Add,
            confirm: (title, message, confirmText) =>
            {
                asked = $"{title} · {message} · {confirmText}";
                return Task.FromResult(true);
            });
        await viewModel.ScanAsync(temp.Root);
        viewModel.TableRows.First(row => row.Id == "STKH-001").SelectCommand.Execute(null);

        await viewModel.DeleteSelectedNodeAsync();

        var text = await File.ReadAllTextAsync(sourcePath);
        Assert.DoesNotContain("\"STKH-001\"", text, StringComparison.Ordinal);
        Assert.Contains("\"SYS2-001\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("\n\n\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain(viewModel.TableRows, row => row.Id == "STKH-001");
        Assert.Contains("STKH-001", asked, StringComparison.Ordinal);
        Assert.Contains("Delete item", asked, StringComparison.Ordinal);
        Assert.Contains(statuses, status => status.Contains("Deleted STKH-001", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task Declining_the_delete_confirm_leaves_the_file_untouched()
    {
        using var temp = new TempDirectory();
        var sourcePath = Path.Combine(temp.Root, "requirements.md");
        await File.WriteAllTextAsync(sourcePath, Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            confirm: (_, _, _) => Task.FromResult(false));
        await viewModel.ScanAsync(temp.Root);
        viewModel.TableRows.First(row => row.Id == "SYS2-001").SelectCommand.Execute(null);

        await viewModel.DeleteSelectedNodeAsync();

        Assert.Equal(Requirements, await File.ReadAllTextAsync(sourcePath));
        Assert.Contains(viewModel.TableRows, row => row.Id == "SYS2-001");
    }

    [AvaloniaFact]
    public async Task Deleting_without_a_selected_item_reports_what_is_missing()
    {
        using var temp = new TempDirectory();
        var statuses = new List<string>();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            statuses.Add);
        await viewModel.ScanAsync(temp.Root);

        await viewModel.DeleteSelectedNodeAsync();

        Assert.Null(viewModel.SelectedNode);
        Assert.Contains("Select a trace item to delete.", statuses);
    }

    [AvaloniaFact]
    public async Task The_saved_view_delete_is_live_only_while_a_view_is_selected()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        // With no saved view there is nothing this button could delete, so it is disabled
        // instead of accepting a click and doing nothing.
        Assert.False(viewModel.DeleteSavedViewCommand.CanExecute(null));

        viewModel.NewViewName = "Only SYS.2";
        await viewModel.SaveCurrentViewCommand.ExecuteAsync(null);

        Assert.Single(viewModel.SavedViews);
        Assert.True(viewModel.DeleteSavedViewCommand.CanExecute(null));

        await viewModel.DeleteSavedViewCommand.ExecuteAsync(null);

        Assert.Empty(viewModel.SavedViews);
        Assert.False(viewModel.DeleteSavedViewCommand.CanExecute(null));
        Assert.Contains("deleted", viewModel.SavedViewStatusText, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task New_documents_prefill_the_module_folder_and_its_own_sequence()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "review.md"), """
            ```polypane-doc
            {"id":"DOC-SYS1-001","title":"Existing record","version":"1.0","status":"Approved","links":[]}
            ```
            """);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.TableRows.First(row => row.Id == "STKH-001").SelectCommand.Execute(null);

        viewModel.ShowDocumentTemplateCommand.Execute(null);

        Assert.Equal("DOC-SYS1-002", viewModel.TemplateId);
        Assert.Equal("documents/sys.1/DOC-SYS1-002.md", viewModel.TemplatePath);
    }

    [AvaloniaFact]
    public async Task An_identifier_that_already_exists_blocks_the_create()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.TableRows.First(row => row.Id == "STKH-001").SelectCommand.Execute(null);
        viewModel.ShowItemTemplateCommand.Execute(null);
        viewModel.TemplateTitle = "Duplicated by hand";

        Assert.False(viewModel.IsTemplateIdDuplicate);
        Assert.True(viewModel.CanCreateFromTemplate);

        viewModel.TemplateId = "stkh-001";

        Assert.True(viewModel.IsTemplateIdDuplicate);
        Assert.False(viewModel.CanCreateFromTemplate);
        Assert.Contains("stkh-001", viewModel.TemplateIdWarning, StringComparison.Ordinal);

        await viewModel.CreateFromTemplateCommand.ExecuteAsync(null);

        Assert.Contains("already exists", viewModel.TemplateStatusText, StringComparison.Ordinal);
        Assert.Equal(5, (await new MarkdownTraceScanner().ScanAsync(temp.Root)).Declarations.Count);

        viewModel.TemplateId = "STKH-009";

        Assert.False(viewModel.IsTemplateIdDuplicate);
        Assert.True(viewModel.CanCreateFromTemplate);
    }

    [AvaloniaFact]
    public async Task A_document_identifier_is_checked_against_documents_too()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "review.md"), """
            ```polypane-doc
            {"id":"DOC-SYS1-001","title":"Existing record","version":"1.0","status":"Approved","links":[]}
            ```
            """);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.ShowDocumentTemplateCommand.Execute(null);
        Assert.Equal("DOC-001", viewModel.TemplateId);

        viewModel.TemplateId = "DOC-SYS1-001";

        Assert.True(viewModel.IsTemplateIdDuplicate);
        Assert.False(viewModel.CanCreateFromTemplate);
    }

    [AvaloniaFact]
    public async Task Process_groups_start_collapsed_and_the_selection_opens_its_own()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        // The scan selects the first item, so exactly its group opens and the rest stay folded.
        Assert.Equal(["SYS.1"], viewModel.ExpandedGroups);
        Assert.Single(viewModel.Groups, group => group.IsExpanded);

        viewModel.TableRows.First(row => row.Id == "SYS3-001").SelectCommand.Execute(null);

        var group = viewModel.Groups.First(candidate => candidate.Name == "SYS.3");
        Assert.True(group.IsExpanded);
        Assert.Equal("\u25be", group.Chevron);
        Assert.Equal(["SYS.1", "SYS.3"], viewModel.ExpandedGroups);

        group.ToggleCommand.Execute(null);
        Assert.False(group.IsExpanded);
        Assert.Equal("\u25b8", group.Chevron);
        Assert.Equal(["SYS.1"], viewModel.ExpandedGroups);

        viewModel.ApplyExpandedGroups(["SYS.2", "SYS.2", " "]);

        Assert.True(viewModel.Groups.First(candidate => candidate.Name == "SYS.2").IsExpanded);
        Assert.False(viewModel.Groups.First(candidate => candidate.Name == "SYS.1").IsExpanded);
        Assert.Equal(["SYS.2"], viewModel.ExpandedGroups);
    }

    [AvaloniaFact]
    public async Task Only_the_last_item_of_a_group_ends_the_tree_rail()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        foreach (var group in viewModel.Groups)
        {
            Assert.Equal([group.Nodes[^1].Id], group.Nodes.Where(node => node.IsLastInGroup).Select(node => node.Id));
        }

        Assert.All(viewModel.Groups, group => Assert.NotEmpty(group.Nodes));
    }

    /// <summary>Stands in for a login keychain that refuses access.</summary>
    private sealed class LockedBackend : IAiSecretBackend
    {
        public string? Read(string service, string account) =>
            throw new KeychainException("the login keychain is locked", -25308);

        public void Write(string service, string account, string secret) =>
            throw new KeychainException("the login keychain is locked", -25308);

        public void Delete(string service, string account) =>
            throw new KeychainException("the login keychain is locked", -25308);
    }

    [AvaloniaFact]
    public void Ai_settings_dialog_requires_a_key_for_remote_endpoints()
    {
        var dialog = new AiSettingsDialogViewModel(new AiSettingsDraft());
        dialog.BaseUrl = "https://ai.example/v1";
        dialog.Model = "review-model";

        Assert.Null(dialog.TryCreateDraft());
        Assert.Contains("API key", dialog.ErrorText, StringComparison.Ordinal);

        dialog.ApiKey = "  sk-typed  ";
        var draft = dialog.TryCreateDraft();
        Assert.NotNull(draft);
        Assert.Equal("sk-typed", draft.ApiKey);
        Assert.Equal("https://ai.example/v1", draft.BaseUrl);
        Assert.Empty(dialog.ErrorText);
    }

    [AvaloniaFact]
    public void Ai_settings_dialog_accepts_a_stored_key_or_a_loopback_endpoint()
    {
        var stored = new AiSettingsDialogViewModel(new AiSettingsDraft
        {
            HasStoredKey = true,
            BaseUrl = "https://ai.example/v1",
            Model = "review-model"
        });
        var kept = stored.TryCreateDraft();
        Assert.NotNull(kept);
        Assert.Equal(string.Empty, kept.ApiKey);
        Assert.Equal("Stored", stored.StoredKeyBadge);

        var local = new AiSettingsDialogViewModel(new AiSettingsDraft());
        local.BaseUrl = "http://127.0.0.1:11434/v1";
        local.Model = "local-model";
        Assert.NotNull(local.TryCreateDraft());
        Assert.Equal("Not stored", local.StoredKeyBadge);
    }

    [AvaloniaFact]
    public void Ai_settings_dialog_masks_the_key_field()
    {
        var dialog = new AiSettingsDialog(new AiSettingsDialogViewModel(new AiSettingsDraft
        {
            BaseUrl = "https://ai.example/v1",
            Model = "review-model"
        }));

        var box = dialog.FindControl<TextBox>("ApiKeyBox");

        Assert.NotNull(box);
        Assert.NotEqual('\0', box.PasswordChar);
    }

    [AvaloniaFact]
    public async Task Ai_drawer_keeps_the_chatbot_and_the_one_click_shortcuts()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "docs", "srs.md"), AiDocument);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: (_, _) => Task.FromResult<IAiAssistant?>(new FakeAiAssistant()));
        await viewModel.ScanAsync(temp.Root);
        viewModel.ShowItemTemplateCommand.Execute(null);
        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            viewModel.ShowAiPanelCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            var drawer = view.FindControl<Border>("AiDrawer");
            Assert.NotNull(drawer);
            Assert.True(drawer.IsVisible);

            // The chatbot itself stays: Ask / Propose changes mode switches are unchanged.
            var buttons = drawer.GetVisualDescendants().OfType<Button>().ToList();
            Assert.Contains(buttons, button => Equals(button.Content, "Ask"));
            Assert.Contains(buttons, button => Equals(button.Content, "Propose changes"));
            Assert.Contains(buttons, button => Equals(button.Content, "Send"));

            // The one-click shortcuts keep pointing at the same commands as AI draft / AI review.
            var draftCopy = view.FindControl<Button>("AiDraftCopyButton");
            var reviewCopy = view.FindControl<Button>("AiReviewCopyButton");
            Assert.NotNull(draftCopy);
            Assert.NotNull(reviewCopy);
            Assert.Same(viewModel.AiDraftCommand, draftCopy.Command);
            Assert.Same(viewModel.AiReviewCommand, reviewCopy.Command);
            Assert.True(draftCopy.IsVisible);
            Assert.True(reviewCopy.IsVisible);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public async Task Ai_proposal_keeps_the_disk_untouched_until_apply()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        var path = Path.Combine(temp.Root, "docs", "srs.md");
        await File.WriteAllTextAsync(path, AiDocument);
        var assistant = new FakeAiAssistant();
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: (_, _) => Task.FromResult<IAiAssistant?>(assistant));
        await viewModel.ScanAsync(temp.Root);

        viewModel.ShowAiProposeChangeCommand.Execute(null);
        Assert.True(viewModel.IsAiProposeMode);
        Assert.True(viewModel.IsAiPanelOpen);
        viewModel.AiPrompt = "Make the timing measurable";
        await viewModel.SendAiPromptCommand.ExecuteAsync(null);

        Assert.True(viewModel.HasAiProposal);
        Assert.Contains("react within 200 ms", viewModel.AiProposalDiff, StringComparison.Ordinal);
        Assert.Contains("Proposal only", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(AiDocument, await File.ReadAllTextAsync(path));
        Assert.Equal("DOC-SRS", assistant.LastProposalRequest?.DocumentId);
        Assert.Equal(
            AiProposalText.HashProse(AiDocument),
            assistant.LastProposalRequest?.ProseHash);

        await viewModel.ApplyAiProposalCommand.ExecuteAsync(null);

        var applied = await File.ReadAllTextAsync(path);
        Assert.Contains("react within 200 ms", applied, StringComparison.Ordinal);
        Assert.DoesNotContain("react quickly when needed", applied, StringComparison.Ordinal);
        Assert.Contains(
            """{"id":"DOC-SRS","title":"SRS","version":"0.1.0","status":"Draft"}""",
            applied,
            StringComparison.Ordinal);
        Assert.False(viewModel.HasAiProposal);
        var actions = (await new TraceAuditLog(temp.Root).ReadAsync())
            .Select(entry => entry.Action)
            .ToArray();
        Assert.Contains(TraceAuditActions.AiPropose, actions);
        Assert.Contains(TraceAuditActions.AiApply, actions);
    }

    [AvaloniaFact]
    public async Task Ai_apply_is_rejected_when_the_document_changed_after_the_proposal()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        var path = Path.Combine(temp.Root, "docs", "srs.md");
        await File.WriteAllTextAsync(path, AiDocument);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            aiAssistantFactory: (_, _) => Task.FromResult<IAiAssistant?>(new FakeAiAssistant()));
        await viewModel.ScanAsync(temp.Root);

        viewModel.ShowAiProposeChangeCommand.Execute(null);
        viewModel.AiPrompt = "Make the timing measurable";
        await viewModel.SendAiPromptCommand.ExecuteAsync(null);
        Assert.True(viewModel.HasAiProposal);

        var edited = AiDocument.Replace("react quickly", "react slowly", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, edited);
        await viewModel.ApplyAiProposalCommand.ExecuteAsync(null);

        Assert.Contains("changed on disk", viewModel.AiStatusText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(edited, await File.ReadAllTextAsync(path));
        Assert.True(viewModel.HasAiProposal);
    }

    [AvaloniaFact]
    public async Task Block_edit_writes_only_its_range_and_audits_the_change()
    {
        using var temp = new TempDirectory();
        var path = await WriteBlockEditDocumentAsync(temp.Root);
        const string document = BlockEditDocument;
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(viewModel);

        var block = MarkdownBlockEditor.ReadBlocks(viewModel.DocumentMarkdown)
            .Single(candidate => candidate.Text.Contains("200 ms", StringComparison.Ordinal));

        var message = await viewModel.SaveBlockAsync(block, "The door shall stop within 100 ms.");

        Assert.Null(message);
        Assert.Equal(
            document.Replace("200 ms", "100 ms", StringComparison.Ordinal),
            await File.ReadAllTextAsync(path));
        Assert.Contains("Saved", viewModel.DocumentBlockStatus, StringComparison.Ordinal);
        Assert.False(viewModel.DocumentBlockStatusIsError);
        var actions = (await new TraceAuditLog(temp.Root).ReadAsync()).Select(entry => entry.Action).ToArray();
        Assert.Contains(TraceAuditActions.DocumentEdit, actions);
        Assert.DoesNotContain(TraceAuditActions.DocumentSave, actions);
    }

    [AvaloniaFact]
    public async Task Block_edit_is_rejected_when_the_file_changed_after_loading()
    {
        using var temp = new TempDirectory();
        var path = await WriteBlockEditDocumentAsync(temp.Root);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(viewModel);
        var block = MarkdownBlockEditor.ReadBlocks(viewModel.DocumentMarkdown)
            .Single(candidate => candidate.Text.Contains("200 ms", StringComparison.Ordinal));

        var external = BlockEditDocument.Replace("Second paragraph.", "Edited elsewhere.", StringComparison.Ordinal);
        await File.WriteAllTextAsync(path, external);
        var message = await viewModel.SaveBlockAsync(block, "The door shall stop within 100 ms.");

        Assert.NotNull(message);
        Assert.Contains("changed on disk", message, StringComparison.OrdinalIgnoreCase);
        Assert.True(viewModel.DocumentBlockStatusIsError);
        Assert.Equal(external, await File.ReadAllTextAsync(path));
    }

    [AvaloniaFact]
    public async Task Block_edit_waits_for_a_dirty_source_draft()
    {
        using var temp = new TempDirectory();
        var path = await WriteBlockEditDocumentAsync(temp.Root);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(viewModel);
        var block = MarkdownBlockEditor.ReadBlocks(viewModel.DocumentMarkdown)
            .Single(candidate => candidate.Text.Contains("200 ms", StringComparison.Ordinal));

        viewModel.ToggleDocumentEditCommand.Execute(null);
        viewModel.DocumentSourceText += "\nPending source draft.";
        Assert.True(viewModel.IsDocumentDirty);

        var message = await viewModel.SaveBlockAsync(block, "The door shall stop within 100 ms.");

        Assert.NotNull(message);
        Assert.Contains("discard", message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(BlockEditDocument, await File.ReadAllTextAsync(path));
    }

    [AvaloniaFact]
    public async Task Rendered_document_shows_prose_after_a_node_is_selected()
    {
        using var temp = new TempDirectory();
        await WriteBlockEditDocumentAsync(temp.Root);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(viewModel);

        var view = new TraceExplorerView { DataContext = viewModel };
        var window = new Window { Width = 1500, Height = 900, Content = view };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();

            var markdown = view.FindControl<MarkdownDocumentView>("MarkdownDocument");
            Assert.NotNull(markdown);
            Assert.NotEmpty(markdown!.Children);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void Rendered_document_shows_local_images_and_captions_missing_ones()
    {
        using var temp = new TempDirectory();
        Directory.CreateDirectory(Path.Combine(temp.Root, "assets"));
        File.WriteAllBytes(Path.Combine(temp.Root, "assets", "arch.png"), OnePixelPng);

        var view = new MarkdownDocumentView();
        view.Render(
            "![arch](assets/arch.png)\n\n![gone](assets/missing.png)",
            0,
            _ => { },
            _ => { },
            imageBaseDir: temp.Root);

        var images = view.GetLogicalDescendants().OfType<Image>().ToList();
        Assert.Single(images);
        Assert.Contains(
            view.GetLogicalDescendants().OfType<TextBlock>(),
            text => text.Text is not null && text.Text.Contains("missing.png", StringComparison.Ordinal));
    }

    private static readonly byte[] OnePixelPng = Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    [AvaloniaFact]
    public async Task Inserting_an_image_copies_it_into_the_document_folder()
    {
        using var temp = new TempDirectory();
        await WriteBlockEditDocumentAsync(temp.Root);
        var source = Path.Combine(temp.Root, "arch.png");
        await File.WriteAllBytesAsync(source, OnePixelPng);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { },
            pickImage: _ => Task.FromResult<string?>(source));
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(viewModel);

        var first = await viewModel.ImportBlockImageAsync();
        var second = await viewModel.ImportBlockImageAsync();

        Assert.Equal("assets/arch.png", first);
        Assert.Equal("assets/arch-1.png", second);
        Assert.True(File.Exists(Path.Combine(temp.Root, "assets", "arch.png")));
        Assert.True(File.Exists(Path.Combine(temp.Root, "assets", "arch-1.png")));
        Assert.False(viewModel.DocumentBlockStatusIsError);
    }

    [AvaloniaFact]
    public async Task Module_view_lists_headings_items_and_documents_in_source_order()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "srs.md"), ModuleDocument);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(
            viewModel,
            () => viewModel.DocumentModuleRows.Any(row => row.Kind == DocumentModuleRowKind.Document));

        viewModel.SetDocumentModeCommand.Execute("Module");

        Assert.True(viewModel.IsModuleDocument);
        Assert.False(viewModel.IsRenderedDocument);
        Assert.False(viewModel.ShowSourceList);
        Assert.Equal(
            [DocumentModuleRowKind.Heading, DocumentModuleRowKind.Item, DocumentModuleRowKind.Document],
            viewModel.DocumentModuleRows.Select(row => row.Kind));
        Assert.Equal(
            ["H1", "SYS2-001", "DOC-DOOR"],
            viewModel.DocumentModuleRows.Select(row => row.Label));
        Assert.Equal("Door module", viewModel.DocumentModuleRows[0].Title);
        Assert.Equal("Draft", viewModel.DocumentModuleRows[1].Detail);
        Assert.True(viewModel.DocumentModuleRows[1].IsSelected);

        var heading = viewModel.DocumentModuleRows[0];
        heading.NavigateCommand.Execute(null);

        Assert.True(viewModel.IsRenderedDocument);
        Assert.Equal(1, viewModel.DocumentFocusLine);
    }

    [AvaloniaFact]
    public async Task Module_rename_rewrites_the_item_block_and_audits()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "srs.md");
        await File.WriteAllTextAsync(path, ModuleDocument);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(viewModel);
        viewModel.SetDocumentModeCommand.Execute("Module");
        var row = viewModel.DocumentModuleRows.First(candidate => candidate.Label == "SYS2-001");

        viewModel.BeginModuleTitleEdit(row);
        Assert.True(row.IsEditing);
        Assert.Equal("Door stop", row.DraftTitle);

        row.DraftTitle = "Door latch";
        await row.SaveEditCommand.ExecuteAsync(null);

        Assert.False(row.IsEditing);
        Assert.Equal(
            ModuleDocument.Replace("\"title\":\"Door stop\"", "\"title\":\"Door latch\"", StringComparison.Ordinal),
            await File.ReadAllTextAsync(path));
        Assert.Equal(
            "Door latch",
            viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001").Node.Title);
        Assert.Equal("Door latch", viewModel.DocumentModuleRows.First(candidate => candidate.Label == "SYS2-001").Title);
        Assert.Contains("Renamed SYS2-001", viewModel.DocumentBlockStatus, StringComparison.Ordinal);
        Assert.Contains(
            TraceAuditActions.DocumentEdit,
            (await new TraceAuditLog(temp.Root).ReadAsync()).Select(entry => entry.Action));
    }

    [AvaloniaFact]
    public async Task Module_rename_uses_the_document_editor_for_doc_blocks()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Root, "srs.md");
        await File.WriteAllTextAsync(path, ModuleDocument);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.Groups.SelectMany(group => group.Nodes).First(node => node.Id == "SYS2-001")
            .SelectCommand.Execute(null);
        await WaitForDocumentAsync(
            viewModel,
            () => viewModel.DocumentModuleRows.Any(row => row.Label == "DOC-DOOR"));
        viewModel.SetDocumentModeCommand.Execute("Module");
        var row = viewModel.DocumentModuleRows.First(candidate => candidate.Label == "DOC-DOOR");

        viewModel.BeginModuleTitleEdit(row);
        row.DraftTitle = "Door specification v1";
        await row.SaveEditCommand.ExecuteAsync(null);

        var written = await File.ReadAllTextAsync(path);
        Assert.Contains("\"title\": \"Door specification v1\"", written, StringComparison.Ordinal);
        Assert.Contains("\"title\":\"Door stop\"", written, StringComparison.Ordinal);
        Assert.Equal(
            "Door specification v1",
            viewModel.Documents.Single(document => document.Id == "DOC-DOOR").Title);
    }

    private static async Task<string> WriteBlockEditDocumentAsync(string root)
    {
        var path = Path.Combine(root, "srs.md");
        await File.WriteAllTextAsync(path, BlockEditDocument);
        return path;
    }

    /// <summary>
    /// The document load runs off the selection command; pump until it lands. The
    /// optional predicate waits for the module projection the test reads next.
    /// </summary>
    private static async Task WaitForDocumentAsync(TraceExplorerViewModel viewModel, Func<bool>? isReady = null)
    {
        bool Ready() => viewModel.HasDocument && (isReady?.Invoke() ?? true);
        for (var attempt = 0; attempt < 200 && !Ready(); attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(10);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(Ready());
    }

    private const string BlockEditDocument = """
        # Door module

        The door shall stop within 200 ms.

        ```polypane
        {"id":"SYS2-001","kind":"SystemRequirement","title":"Door stop","processes":["SYS.2"]}
        ```

        Second paragraph.
        """;

    private const string ModuleDocument = """
        # Door module

        The door shall stop within 200 ms.

        ```polypane
        {"id":"SYS2-001","kind":"SystemRequirement","title":"Door stop","processes":["SYS.2"],"attributes":{"status":"Draft"}}
        ```

        ```polypane-doc
        {"id":"DOC-DOOR","title":"Door specification","version":"1.0","status":"Draft"}
        ```

        Second paragraph.
        """;

    private const string AiDocument = """
        # Software requirements specification

        The system shall react quickly when needed.

        ```polypane-doc
        {"id":"DOC-SRS","title":"SRS","version":"0.1.0","status":"Draft"}
        ```
        """;

    private sealed class FakeAiAssistant : IAiAssistant
    {
        public AiDraftResult DraftResult { get; } = new()
        {
            Model = "fake-draft-model",
            Markdown = "## AI draft\n\nThe system shall stop safely.",
            ContentHash = "draft-content-hash"
        };

        public AiReviewResult ReviewResult { get; } = new()
        {
            Model = "fake-review-model",
            ContentHash = "review-content-hash",
            Findings =
            [
                new AiReviewFinding
                {
                    Severity = "warning",
                    Message = "The trigger is ambiguous.",
                    File = "docs/srs.md",
                    Line = 3,
                    Suggestion = "Name the triggering event."
                }
            ]
        };

        public AiDraftRequest? LastDraftRequest { get; private set; }
        public AiReviewRequest? LastReviewRequest { get; private set; }
        public AiChatRequest? LastChatRequest { get; private set; }
        public AiProposalRequest? LastProposalRequest { get; private set; }
        public AiChatResult ChatResult { get; set; } = new()
        {
            Model = "fake-chat-model",
            Markdown = "The timing lives in `docs/srs.md:3`.",
            ContentHash = "chat-content-hash"
        };
        public AiProposal Proposal { get; set; } = new()
        {
            Summary = "Make the timing measurable",
            DocumentId = "DOC-SRS",
            Edits =
            [
                new AiProposalEdit
                {
                    Find = "The system shall react quickly when needed.",
                    Replace = "The system shall react within 200 ms."
                }
            ]
        };

        public Task<AiDraftResult> DraftAsync(
            AiDraftRequest request,
            CancellationToken cancellationToken = default)
        {
            LastDraftRequest = request;
            return Task.FromResult(DraftResult);
        }

        public Task<AiReviewResult> ReviewAsync(
            AiReviewRequest request,
            CancellationToken cancellationToken = default)
        {
            LastReviewRequest = request;
            return Task.FromResult(ReviewResult);
        }

        public Task<AiChatResult> AskAsync(
            AiChatRequest request,
            CancellationToken cancellationToken = default)
        {
            LastChatRequest = request;
            return Task.FromResult(ChatResult);
        }

        public Task<AiProposalResult> ProposeAsync(
            AiProposalRequest request,
            CancellationToken cancellationToken = default)
        {
            LastProposalRequest = request;
            return Task.FromResult(new AiProposalResult
            {
                Model = "fake-chat-model",
                Proposal = Proposal,
                ContentHash = "proposal-content-hash"
            });
        }
    }

    [AvaloniaFact]
    public async Task Knowledge_view_groups_wiki_pages_and_filters_them()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs", "wiki"));
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "docs", "wiki", "logging.md"),
            """
            # Logging Convention

            ```polypane-doc
            {"id":"WIKI-LOG","title":"Logging Convention","kind":"wiki","tags":["runtime"],"owner":"arch","version":"1.0","status":"Approved","approvedBy":"lead","links":["SYS2-001"]}
            ```
            """);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        Assert.True(viewModel.IsDocumentsView);
        Assert.Single(viewModel.Documents);

        viewModel.ShowKnowledgeCommand.Execute(null);

        Assert.True(viewModel.IsKnowledgeView);
        var group = Assert.Single(viewModel.KnowledgeGroups);
        Assert.Equal(Path.Combine("docs", "wiki").Replace('\\', '/'), group.Title);
        var page = Assert.Single(group.Pages);
        Assert.True(page.IsWiki);
        Assert.Contains("runtime", page.KindText, StringComparison.Ordinal);
        Assert.True(viewModel.HasKnowledgePages);

        viewModel.KnowledgeFilter = "logging";
        Assert.Single(viewModel.KnowledgeGroups);

        viewModel.KnowledgeFilter = "no-such-page";
        Assert.Empty(viewModel.KnowledgeGroups);
        Assert.False(viewModel.HasKnowledgePages);
    }

    [AvaloniaFact]
    public async Task Selecting_a_wiki_page_does_not_drive_the_item_pane()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "logging.md"),
            """
            ```polypane-doc
            {"id":"WIKI-LOG","title":"Logging Convention","kind":"wiki","version":"1.0","status":"Approved","links":["SYS2-001"]}
            ```
            """);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        viewModel.ShowKnowledgeCommand.Execute(null);
        var page = Assert.Single(Assert.Single(viewModel.KnowledgeGroups).Pages);
        var selectionBefore = viewModel.SelectionTitle;
        page.SelectCommand.Execute(null);

        Assert.Equal("WIKI-LOG", viewModel.SelectedDocument?.Id);
        Assert.Equal(selectionBefore, viewModel.SelectionTitle);
    }

    [AvaloniaFact]
    public async Task Graph_view_draws_items_and_documents_and_honours_its_filters()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "docs", "srs.md"),
            """
            ```polypane-doc
            {"id":"DOC-SRS","title":"System specification","version":"1.0","status":"Approved","approvedBy":"lead","links":["SYS3-001"]}
            ```
            """);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        viewModel.SetAssuranceViewCommand.Execute("Graph");

        Assert.True(viewModel.IsGraphSelected);
        Assert.True(viewModel.VModel.IsGraphMode);
        Assert.Equal(5, viewModel.VModel.GraphNodes.Count(node => !node.IsDocument));
        Assert.Single(viewModel.VModel.GraphNodes, node => node.IsDocument && node.Id == "DOC-SRS");
        var sys3 = viewModel.VModel.GraphNodes.First(node => node.Id == "SYS3-001");
        Assert.True(sys3.HasGap);
        Assert.DoesNotContain("no_evidence", sys3.GapText, StringComparison.Ordinal);
        Assert.Contains(viewModel.VModel.GraphNodes, node => node.Id == "SYS5-001" && node.HasGap);
        Assert.Contains("5 item(s)", viewModel.VModel.GraphCountText, StringComparison.Ordinal);

        viewModel.VModel.ShowGraphDocuments = false;

        Assert.DoesNotContain(viewModel.VModel.GraphNodes, node => node.IsDocument);
        Assert.Equal(0, viewModel.VModel.GraphMap.DocumentCount);

        viewModel.VModel.ShowGraphDocuments = true;
        viewModel.VModel.FocusGraphGaps = true;

        var focused = viewModel.VModel.GraphMap;
        Assert.All(
            focused.Nodes,
            node => Assert.True(
                node.IsGap || focused.Edges.Any(edge => edge.From == node.Key || edge.To == node.Key)));
    }

    [AvaloniaFact]
    public async Task Clicking_a_graph_node_selects_the_item_or_the_document()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "docs", "srs.md"),
            """
            ```polypane-doc
            {"id":"DOC-SRS","title":"System specification","version":"1.0","status":"Approved","approvedBy":"lead","links":["SYS3-001"]}
            ```
            """);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.SetAssuranceViewCommand.Execute("Graph");

        var item = viewModel.VModel.GraphNodes.First(node => node.Id == "SYS4-001");
        item.SelectCommand.Execute(null);

        Assert.Equal("SYS4-001", viewModel.SelectedNode?.Id);
        Assert.True(item.IsSelected);
        Assert.DoesNotContain(viewModel.VModel.GraphNodes, node => node.IsSelected && node.Id != "SYS4-001");

        var document = viewModel.VModel.GraphNodes.First(node => node.IsDocument);
        var selectionBefore = viewModel.SelectionTitle;
        document.SelectCommand.Execute(null);

        Assert.Equal("DOC-SRS", viewModel.SelectedDocument?.Id);
        Assert.Equal(selectionBefore, viewModel.SelectionTitle);
    }

    [AvaloniaFact]
    public async Task Galaxy_view_clusters_items_and_documents_by_type()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        Directory.CreateDirectory(Path.Combine(temp.Root, "docs"));
        await File.WriteAllTextAsync(
            Path.Combine(temp.Root, "docs", "srs.md"),
            """
            ```polypane-doc
            {"id":"DOC-SRS","title":"System specification","version":"1.0","status":"Approved","approvedBy":"lead","links":["SYS3-001"]}
            ```
            """);

        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);

        viewModel.SetAssuranceViewCommand.Execute("Galaxy");

        Assert.True(viewModel.IsGalaxySelected);
        Assert.True(viewModel.VModel.IsGalaxyMode);
        Assert.Equal(5, viewModel.VModel.GalaxyNodes.Count(node => !node.IsDocument));
        Assert.Single(viewModel.VModel.GalaxyNodes, node => node.IsDocument && node.Id == "DOC-SRS");
        Assert.Equal(6, viewModel.VModel.GalaxyClusters.Count);
        Assert.Contains(viewModel.VModel.GalaxyTypes, type => type.Text == "System Requirement (1)");
        Assert.Contains(viewModel.VModel.GalaxyTypes, type => type.Text == "Document · requirement (1)");
        Assert.Contains("5 item(s)", viewModel.VModel.GalaxyCountText, StringComparison.Ordinal);
        Assert.All(
            viewModel.VModel.GalaxyClusters,
            cluster => Assert.True(cluster.Width > 0 && cluster.Height > 0));
    }

    [AvaloniaFact]
    public async Task Galaxy_type_chips_narrow_the_map_and_all_brings_it_back()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.SetAssuranceViewCommand.Execute("Galaxy");

        var requirementChip = viewModel.VModel.GalaxyTypes
            .First(type => type.Label == "System Requirement");
        requirementChip.SelectCommand.Execute(null);

        Assert.False(viewModel.VModel.IsGalaxyAllTypesActive);
        Assert.Equal("item:SystemRequirement", viewModel.VModel.GalaxyTypeKey);
        Assert.Single(viewModel.VModel.GalaxyClusters);
        Assert.Equal("SYS2-001", Assert.Single(viewModel.VModel.GalaxyNodes).Id);
        Assert.Contains("hidden by the type filter", viewModel.VModel.GalaxySummaryText, StringComparison.Ordinal);

        viewModel.VModel.GalaxyTypes
            .Single(type => type.Key == "item:SystemRequirement")
            .SelectCommand.Execute(null);

        Assert.True(viewModel.VModel.IsGalaxyAllTypesActive);
        Assert.Equal(5, viewModel.VModel.GalaxyNodes.Count);
    }

    [AvaloniaFact]
    public async Task Galaxy_zoom_is_clamped_and_selection_still_follows_the_node()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.SetAssuranceViewCommand.Execute("Galaxy");

        viewModel.VModel.SetGalaxyZoom(9);
        Assert.Equal(2, viewModel.VModel.GalaxyZoom);
        viewModel.VModel.SetGalaxyZoom(0.01);
        Assert.Equal(0.25, viewModel.VModel.GalaxyZoom);
        viewModel.VModel.SetGalaxyViewport(600, 400);
        viewModel.VModel.FitGalaxyViewCommand.Execute(null);
        Assert.InRange(viewModel.VModel.GalaxyZoom, 0.25, 2);
        viewModel.VModel.PanGalaxy(12, -6);
        Assert.Equal(12, viewModel.VModel.GalaxyPanX);
        viewModel.VModel.ResetGalaxyViewCommand.Execute(null);
        Assert.Equal(1, viewModel.VModel.GalaxyZoom);
        Assert.Equal(0, viewModel.VModel.GalaxyPanX);

        viewModel.VModel.GalaxyNodes.First(node => node.Id == "SYS4-001").SelectCommand.Execute(null);

        Assert.Equal("SYS4-001", viewModel.SelectedNode?.Id);
        Assert.True(viewModel.VModel.GalaxyNodes.First(node => node.Id == "SYS4-001").IsSelected);
    }

    [AvaloniaFact]
    public async Task Export_graph_writes_a_csv_with_the_visible_nodes()
    {
        using var temp = new TempDirectory();
        await File.WriteAllTextAsync(Path.Combine(temp.Root, "requirements.md"), Requirements);
        var viewModel = new TraceExplorerViewModel(
            () => temp.Root,
            _ => Task.CompletedTask,
            _ => { });
        await viewModel.ScanAsync(temp.Root);
        viewModel.SetAssuranceViewCommand.Execute("Graph");

        await viewModel.VModel.ExportGraphCommand.ExecuteAsync(null);

        var path = Assert.Single(Directory.GetFiles(Path.Combine(temp.Root, "exports"), "graph-*.csv"));
        var lines = await File.ReadAllLinesAsync(path);
        Assert.Equal(viewModel.VModel.GraphMap.Nodes.Count + 2, lines.Length);
        Assert.Contains("Lane,Type,Id,Title,Status,Gaps", lines);
        Assert.Contains("Exported", viewModel.VModel.GraphStatusText, StringComparison.Ordinal);
    }
}

/// <summary>Writes a minimal single-sheet workbook the Excel importer accepts.</summary>
internal static class ExcelTemplate
{
    public static void Write(string path, string sheetName, string[][] rows)
    {
        using var document = SpreadsheetDocument.Create(path, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new S.Workbook();
        var sheets = workbookPart.Workbook.AppendChild(new S.Sheets());
        var sharedPart = workbookPart.AddNewPart<SharedStringTablePart>();
        sharedPart.SharedStringTable = new S.SharedStringTable();
        var shared = new Dictionary<string, int>(StringComparer.Ordinal);
        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var sheetData = new S.SheetData();
        for (var rowIndex = 0; rowIndex < rows.Length; rowIndex++)
        {
            var row = new S.Row { RowIndex = (uint)(rowIndex + 1) };
            for (var columnIndex = 0; columnIndex < rows[rowIndex].Length; columnIndex++)
            {
                row.Append(new S.Cell
                {
                    CellReference = $"{(char)('A' + columnIndex)}{rowIndex + 1}",
                    DataType = S.CellValues.SharedString,
                    CellValue = new S.CellValue(SharedIndex(rows[rowIndex][columnIndex]).ToString(CultureInfo.InvariantCulture))
                });
            }

            sheetData.Append(row);
        }

        worksheetPart.Worksheet = new S.Worksheet(sheetData);
        sheets.Append(new S.Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = 1,
            Name = sheetName
        });
        workbookPart.Workbook.Save();

        int SharedIndex(string value)
        {
            if (shared.TryGetValue(value, out var existing))
            {
                return existing;
            }

            var index = shared.Count;
            shared[value] = index;
            sharedPart.SharedStringTable.AppendChild(new S.SharedStringItem(new S.Text(value)));
            return index;
        }
    }
}

internal sealed class TempDirectory : IDisposable
{
    public TempDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "polypane-app-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class DocumentStatusAssertions
{
    public static SupDocumentStatus StatusOf(TraceExplorerViewModel viewModel, string id) =>
        viewModel.Documents.Single(item => item.Id == id).Document.Status;
}
