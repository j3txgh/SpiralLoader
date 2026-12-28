// SPDX-License-Identifier: AGPL-3.0-only
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Automation;
using Avalonia.Skia;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.Themes.Fluent;
using System.Text.Json;
using System.Security.Cryptography;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;

namespace SpiralLoader.Workbench.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.Contains("--headless-check")||args.Contains("--headless-workflow")||args.Contains("--headless-client-delivery")||args.Contains("--headless-client-author")) {
            AppBuilder.Configure<WorkbenchApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing=false }).SetupWithoutStarting();
            var window=new MainWindow { Width=args.Contains("--wide")?1050:760, Height=args.Contains("--wide")?730:540 };
            window.Show(); window.Measure(new Size(window.Width,window.Height)); window.Arrange(new Rect(0,0,window.Width,window.Height));
            if(window.Content is not Grid || window.Bounds.Width<=0) throw new InvalidOperationException("Window layout did not initialize.");
            int workflow=Array.IndexOf(args,"--headless-workflow");
            if(workflow>=0) {
                if(workflow+2>=args.Length) throw new ArgumentException("Headless workflow requires a new local workspace and first-party package directory.");
                int archive=Array.IndexOf(args,"--archive");
                int preview=Array.IndexOf(args,"--preview-resource");
                int dds=Array.IndexOf(args,"--preview-dds"),bc=Array.IndexOf(args,"--preview-bc");
                var demo=window.RunHeadlessWorkflow(args[workflow+1],args[workflow+2],archive>=0&&archive+1<args.Length?args[archive+1]:null,preview>=0&&preview+1<args.Length?args[preview+1]:null,dds>=0&&dds+1<args.Length?args[dds+1]:null,bc>=0&&bc+1<args.Length?args[bc+1]:null);
                var until=DateTime.UtcNow.AddMinutes(3);
                while(!demo.IsCompleted&&DateTime.UtcNow<until) {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                if(!demo.IsCompleted) throw new IOException("Headless workflow timed out.");
                demo.GetAwaiter().GetResult();
            }
            int delivery=Array.IndexOf(args,"--headless-client-delivery");
            if(delivery>=0)
            {
                if(delivery+4>=args.Length)throw new ArgumentException("Headless delivery requires original workspace, mod package and two local WAD paths.");
                var demo=window.RunHeadlessClientDelivery(args[delivery+1],args[delivery+2],args[delivery+3],args[delivery+4]);
                var until=DateTime.UtcNow.AddMinutes(3);
                while(!demo.IsCompleted&&DateTime.UtcNow<until){Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
                if(!demo.IsCompleted)throw new IOException("Headless client delivery timed out.");
                demo.GetAwaiter().GetResult();
            }
            int author=Array.IndexOf(args,"--headless-client-author");
            if(author>=0)
            {
                if(author+6>=args.Length)throw new ArgumentException("Headless authoring requires workspace, local WAD, PNG, WAV, locale and POI original sources.");
                var demo=window.RunHeadlessClientAuthor(args[author+1],args[author+2],args[author+3],args[author+4],args[author+5],args[author+6]);
                var until=DateTime.UtcNow.AddMinutes(3);
                while(!demo.IsCompleted&&DateTime.UtcNow<until){Dispatcher.UIThread.RunJobs();Thread.Sleep(10);}
                if(!demo.IsCompleted)throw new IOException("Headless client authoring timed out.");
                demo.GetAwaiter().GetResult();
            }
            int task=Array.IndexOf(args,"--task");
            if(task>=0&&task+1<args.Length)window.SelectHeadlessTask(args[task+1]);
            int capture=Array.IndexOf(args,"--capture");
            if(capture>=0&&capture+1<args.Length) {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
                using var frame=window.CaptureRenderedFrame();
                if(frame is null) throw new InvalidOperationException("No headless render frame.");
                frame.Save(args[capture+1]);
            }
            window.Close(); Console.WriteLine("Workbench desktop headless layout initialized; no native window or game launched.");
            return 0;
        }
        return AppBuilder.Configure<WorkbenchApp>().UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }
}

public sealed class WorkbenchApp:Application
{
    public override void Initialize() {
        RequestedThemeVariant=ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }
    public override void OnFrameworkInitializationCompleted() {
        if(ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.MainWindow=new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed record PackageRow(string Id,string Version,bool Enabled,string Folder)
{
    public override string ToString()=> $"{Id}   {Version}   {(Enabled?"Enabled":"Disabled")}";
}

public sealed class MainWindow:Window
{
    readonly TextBox workspace=new(){Text=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"SpiralLoader Workbench"),Watermark="Workbench folder",MinWidth=220};
    readonly TextBox profileName=new(){Watermark="New profile id",MinWidth=110};
    readonly TextBox resourceId=new(){Watermark="Resource pack id"};
    readonly ComboBox authoredPacks=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Select an existing pack"};
    readonly TextBlock activeAuthorPack=new(){Text="No pack selected",TextWrapping=TextWrapping.Wrap,FontWeight=FontWeight.SemiBold};
    readonly TextBox archiveTarget=new(){Watermark="Relative .wad target"};
    readonly TextBox originalFile=new(){Watermark="Original data file path"};
    readonly TextBox originalEntry=new(){Watermark="Relative entry within archive"};
    readonly CheckBox conversionMipmaps=new(){Content="Generate mip chain"};
    readonly ComboBox conversionFormat=new(){ItemsSource=new[]{"bgra8","bc1","bc2","bc3"},SelectedIndex=0,HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="DDS pixel format"};
    readonly Expander resourceEditor=new(){Header="Replace or restore",IsExpanded=false};
    readonly TextBlock selectedOriginal=new(){Text="List original files and select one to review its current bytes.",TextWrapping=TextWrapping.Wrap,FontSize=12};
    readonly ComboBox backupVersions=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Select a verified backup"};
    string? editWorkspace,editPack,editEntry,editSha;
    readonly TextBox metadataName=new(){Watermark="Display name"};
    readonly TextBox metadataVersion=new(){Watermark="Version (0.1.0)"};
    readonly TextBox metadataDescription=new(){Watermark="Description",AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MaxHeight=90};
    readonly Expander metadataEditor=new(){Header="Edit pack details",IsExpanded=false};
    readonly Expander packExport=new(){Header="Portable mod ZIP",IsExpanded=false};
    readonly TextBox portableZip=new(){Watermark="Trusted local mod ZIP"};
    string? metadataWorkspace,metadataId,metadataHash;
    readonly TextBox wadFile=new(){Watermark="Local WAD file"};
    readonly TextBox wadSearch=new(){Watermark="Search entry names"};
    readonly ComboBox stagedWadTargets=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Select staged archive"};
    readonly ComboBox stagedEntries=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Select original staged entry"};
    readonly TextBox stagedEntryFilter=new(){Watermark="Filter staged entries"};
    readonly TextBlock stagedEntryCount=new(){TextWrapping=TextWrapping.Wrap,FontSize=12};
    readonly Expander stagedEntryInspector=new(){Header="Inspect staged resource",IsExpanded=false};
    (string target,string entry)[] knownEntries=[];
    string? wadTargetWorkspace,wadTargetProfile,wadTargetRevision;
    int? wadNext; string? previousWad,previousSearch;
    readonly TextBox authorBasePath=new(){Watermark="Local WAD containing selected entry"};
    readonly TextBox authorContribution=new(){Watermark="Authored contribution path to pin"};
    readonly TextBlock authorTargetSummary=new(){Text="Inspect an exact local target first.",TextWrapping=TextWrapping.Wrap,FontSize=12};
    readonly ComboBox authorSoundFit=new(){ItemsSource=new[]{"exact","pad","trim"},SelectedIndex=0,PlaceholderText="Sound duration fit",HorizontalAlignment=HorizontalAlignment.Stretch};
    sealed record AuthorTargetReview(string Workspace,string Pack,string BasePath,string Entry,string BaseSha,string Kind,int? Next);
    AuthorTargetReview? authorTargetReview;
    Button? authorNextButton,authorBuildButton,authorPinButton;
    readonly TextBlock clientBindingSummary=new(){Text="Load staged archive targets first.",TextWrapping=TextWrapping.Wrap,FontSize=12};
    readonly TextBox clientBasePath=new(){Watermark="Explicit local base WAD"};
    readonly TextBox clientReceipt=new(){Watermark="Completed pack receipt SHA-256"};
    bool showingClientBase;
    readonly Dictionary<string,(string Path,string Sha)> clientBases=new(StringComparer.Ordinal);
    string? projectedClientReceipt;
    Button? checkClientButton,buildClientButton,verifyClientButton;
    readonly ComboBox profiles=new(){MinWidth=130,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly ListBox mods=new(){MinHeight=0,Background=new SolidColorBrush(Color.Parse("#1C192A"))};
    readonly TextBlock status=new(){Text="Choose or initialize a local workspace. Nothing starts automatically.",TextWrapping=TextWrapping.Wrap};
    readonly TextBlock resultHeadline=new(){Text="Choose an action to inspect a result.",TextWrapping=TextWrapping.Wrap,FontWeight=FontWeight.SemiBold};
    readonly Image texturePreview=new(){MaxHeight=120,MaxWidth=250,Stretch=Stretch.Uniform,IsVisible=false};
    Bitmap? previewBitmap;
    readonly TextBlock texturePreviewNote=new(){IsVisible=false,FontSize=12,TextWrapping=TextWrapping.Wrap};
    readonly ListBox resultRows=new(){MinHeight=0,MaxHeight=220,Background=new SolidColorBrush(Color.Parse("#1C192A"))};
    readonly Expander rawResult=new(){Header="Technical details / JSON",IsExpanded=false};
    readonly TextBox details=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=48};
    readonly List<Button> actions=[];
    readonly TabControl taskPages=new(){HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly Dictionary<Button,TabItem> actionPages=[];
    readonly Dictionary<Button,Expander> actionExpanders=[];
    JsonElement? latestResult;
    bool busy;
    string? CurrentProfile=>profiles.SelectedItem as string;
    PackageRow? CurrentMod=>mods.SelectedItem as PackageRow;
    WorkbenchClient Client=>new(workspace.Text??"");

    public MainWindow()
    {
        Title="SpiralLoader | Mod Workbench"; Width=1050;Height=730;MinWidth=740;MinHeight=520;
        Background=new SolidColorBrush(Color.Parse("#181525"));
        AutomationProperties.SetName(workspace,"Workbench workspace"); AutomationProperties.SetName(profileName,"New profile name"); AutomationProperties.SetName(profiles,"Mod profiles"); AutomationProperties.SetName(mods,"Packages in selected profile"); AutomationProperties.SetName(details,"Latest action result"); AutomationProperties.SetName(resourceId,"Resource pack id"); AutomationProperties.SetName(authoredPacks,"Existing authored resource packs"); AutomationProperties.SetName(archiveTarget,"Archive target"); AutomationProperties.SetName(wadFile,"Local WAD file"); AutomationProperties.SetName(wadSearch,"Search archive entries"); AutomationProperties.SetName(resultRows,"Result entries and conflicts"); AutomationProperties.SetName(stagedWadTargets,"Reviewed staged archive target"); AutomationProperties.SetName(stagedEntries,"Staged original resource entries"); AutomationProperties.SetName(stagedEntryFilter,"Filter staged original entries"); AutomationProperties.SetName(originalFile,"Original resource file"); AutomationProperties.SetName(originalEntry,"Relative resource entry");AutomationProperties.SetName(backupVersions,"Verified original backup versions"); AutomationProperties.SetName(metadataName,"Pack display name"); AutomationProperties.SetName(metadataVersion,"Pack version"); AutomationProperties.SetName(metadataDescription,"Pack description"); AutomationProperties.SetName(portableZip,"Trusted local portable mod ZIP");
        var root=new Grid{Margin=new Thickness(18),RowDefinitions=new RowDefinitions("Auto,Auto,Auto,*,Auto")};
        var header=new StackPanel{Spacing=4};
        header.Children.Add(new TextBlock{Text="SPIRALLOADER",FontSize=13,FontWeight=FontWeight.SemiBold,Foreground=new SolidColorBrush(Color.Parse("#C5A76A"))});
        header.Children.Add(new TextBlock{Text="Mod workbench",FontSize=28,FontWeight=FontWeight.SemiBold});
        header.Children.Add(new TextBlock{Text="Build profiles. Review packages. Stage and recover without changing the original game.",TextWrapping=TextWrapping.Wrap,Foreground=new SolidColorBrush(Color.Parse("#B8B2CA"))});
        root.Children.Add(header);Grid.SetRow(header,0);
        var workspaceRow=new Grid{Margin=new Thickness(0,14,0,8),ColumnDefinitions=new ColumnDefinitions("*,Auto,Auto,Auto"),ColumnSpacing=8};
        workspaceRow.Children.Add(workspace);
        AddGrid(workspaceRow,Button("Browse",BrowseWorkspace),1);
        AddGrid(workspaceRow,Button("Initialize",()=>Action("Initialize",async()=>{await Client.Run("init");await RefreshProfiles();})),2);
        AddGrid(workspaceRow,Button("Refresh",()=>Action("Refresh",RefreshProfiles)),3);
        root.Children.Add(workspaceRow);Grid.SetRow(workspaceRow,1);

        var profileRow=new Grid{Margin=new Thickness(0,0,0,12),ColumnDefinitions=new ColumnDefinitions("Auto,*,*,Auto"),ColumnSpacing=8};
        profileRow.Children.Add(new TextBlock{Text="Profile",VerticalAlignment=VerticalAlignment.Center,FontWeight=FontWeight.SemiBold});
        AddGrid(profileRow,profiles,1);AddGrid(profileRow,profileName,2);
        AddGrid(profileRow,Button("Create profile",()=>Action("Create profile",async()=>{var name=profileName.Text??"";await Client.Run("create",name);await RefreshProfiles(name);})),3);
        root.Children.Add(profileRow);Grid.SetRow(profileRow,2);
        var work=new Grid{ColumnDefinitions=new ColumnDefinitions("260,*"),ColumnSpacing=14};
        StackPanel Section(string heading,string guide) {
            var panel=new StackPanel{Spacing=7,Margin=new Thickness(0,6,4,0)};
            panel.Children.Add(Heading(heading));
            panel.Children.Add(new TextBlock{Text=guide,TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=new SolidColorBrush(Color.Parse("#B8B2CA"))});
            return panel;
        }
        TabItem Page(string label,StackPanel panel) {
            var tab=new TabItem{Header=new TextBlock{Text=label,FontSize=14},Padding=new Thickness(6,5),MinWidth=0,MinHeight=32,Content=new ScrollViewer{Content=panel,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto}};
            foreach(var button in panel.Children.OfType<Button>())actionPages.Add(button,tab);
            foreach(var expander in panel.Children.OfType<Expander>())if(expander.Content is StackPanel nested)
                foreach(var button in nested.Children.OfType<Button>()){actionPages.Add(button,tab);actionExpanders.Add(button,expander);}
            return tab;
        }
        var stagePanel=Section("Review and stage","Check the enabled packages, stage a copy, or restore a previous selection.");
        stagePanel.Children.Add(Button("Verify plan",()=>ProfileAction("plan")));
        stagePanel.Children.Add(Button("Workspace storage",()=>Action("Workspace storage",async()=>PresentResult(await Client.Run("workspace-status")))));
        stagePanel.Children.Add(Button("Stage copy",()=>ProfileAction("stage")));
        stagePanel.Children.Add(Button("Stage status",()=>ProfileAction("stage-status")));
        stagePanel.Children.Add(Button("Compare profile and stage",()=>ProfileAction("stage-diff")));
        stagePanel.Children.Add(Button("Export loader plan",()=>ProfileAction("stage-config")));
        stagePanel.Children.Add(Button("Undo profile change",()=>ProfileAction("rollback")));
        stagePanel.Children.Add(Button("Restore prior stage",()=>ProfileAction("stage-rollback")));

        var packPanel=Section("Resource packs","Create a pack using your own resources, then add it to the profile and stage it.");
        packPanel.Children.Add(Button("Find authored packs",()=>Action("Find authored packs",()=>RefreshAuthoredPacks(true))));
        packPanel.Children.Add(authoredPacks);
        packPanel.Children.Add(resourceId);packPanel.Children.Add(archiveTarget);
        packPanel.Children.Add(Button("Create pack folder",()=>Action("Create resource pack",async()=>{var result=await Client.Run("create-resource",resourceId.Text??"",archiveTarget.Text??"");await RefreshAuthoredPacks(false);PresentResult(result);})));
        packPanel.Children.Add(new Separator());
        packPanel.Children.Add(Button("Add pack to profile",()=>Action("Add authored pack",async()=>{
            if(CurrentProfile is not string profile)throw new InvalidOperationException("Select a profile first.");
            var result=await Client.Run("add-authored",profile,resourceId.Text??"");PresentResult(result);await RefreshMods();
        })));
        var editFields=new StackPanel{Spacing=7};
        editFields.Children.Add(Button("Load pack details",LoadMetadata));
        editFields.Children.Add(metadataName);editFields.Children.Add(metadataVersion);editFields.Children.Add(metadataDescription);
        editFields.Children.Add(Button("Save pack details",SaveMetadata));
        metadataEditor.Content=editFields;packPanel.Children.Add(metadataEditor);
        var filesPanel=Section("Original files","Use your own or licensed data; existing files are never overwritten.");
        filesPanel.Children.Add(activeAuthorPack);
        filesPanel.Children.Add(Button("Choose pack",()=>{taskPages.SelectedIndex=1;return Task.CompletedTask;}));
        filesPanel.Children.Add(Button("List original files",()=>Action("List original files",async()=>PresentResult(await Client.Run("list-authored-resources",resourceId.Text??"")))));


        filesPanel.Children.Add(originalFile);
        filesPanel.Children.Add(Button("Browse original file",BrowseOriginalFile));
        filesPanel.Children.Add(originalEntry);
        filesPanel.Children.Add(Button("Add original resource",()=>Action("Add original resource",async()=>{
            var result=await Client.Run("add-original-resource",resourceId.Text??"",originalFile.Text??"",originalEntry.Text??"");PresentResult(result);
        })));

        filesPanel.Children.Add(new TextBlock{Text="DDS format (match the local target)"});
        filesPanel.Children.Add(conversionFormat);
        filesPanel.Children.Add(conversionMipmaps);
        filesPanel.Children.Add(Button("Convert PNG to new DDS",()=>Action("Convert original PNG",async()=>{
            string[] args=["convert-original-png",resourceId.Text??"",originalFile.Text??"",originalEntry.Text??""];if(conversionMipmaps.IsChecked==true)args=[..args,"mipmaps"];
            if(conversionFormat.SelectedItem is string format)args=[..args,format];
            var result=await Client.Run(args);PresentResult(result);
        })));
        var targetFields=new StackPanel{Spacing=7};
        targetFields.Children.Add(new TextBlock{Text="The original file and entry fields above are used for the selected pack. Inspect its exact existing local WAD entry, then author matching original data. No base pixels, sound samples or text are exported.",TextWrapping=TextWrapping.Wrap,FontSize=12});
        AutomationProperties.SetName(authorBasePath,"Original client archive for authoring");
        AutomationProperties.SetName(authorContribution,"Original contribution to pin");
        AutomationProperties.SetName(authorSoundFit,"Original sound duration fit");
        targetFields.Children.Add(authorBasePath);
        targetFields.Children.Add(Button("Browse authoring base",BrowseAuthorBase));
        targetFields.Children.Add(Button("Inspect client target",()=>InspectAuthorTarget(false)));
        authorNextButton=Button("Next client target records",()=>InspectAuthorTarget(true));targetFields.Children.Add(authorNextButton);
        targetFields.Children.Add(authorTargetSummary);
        targetFields.Children.Add(new TextBlock{Text="Sound duration (exact by default)",TextWrapping=TextWrapping.Wrap,FontSize=12});
        targetFields.Children.Add(authorSoundFit);
        authorBuildButton=Button("Author matching client resource",AuthorMatchingResource);targetFields.Children.Add(authorBuildButton);
        targetFields.Children.Add(authorContribution);
        authorPinButton=Button("Pin reviewed original entry",PinAuthorContribution);targetFields.Children.Add(authorPinButton);
        filesPanel.Children.Add(new Expander{Header="Existing client target authoring",IsExpanded=false,Content=targetFields});
        var geometryFields=new StackPanel{Spacing=7};
        geometryFields.Children.Add(new TextBlock{Text="Use original JSON and a new relative entry above. These create original-only custom-area assets, never replace an existing game collision or quest file.",TextWrapping=TextWrapping.Wrap,FontSize=12});
        geometryFields.Children.Add(Button("Build original BCD geometry",()=>BuildOriginalAreaAsset("build-original-bcd")));
        geometryFields.Children.Add(Button("Build original POI markers",()=>BuildOriginalAreaAsset("build-original-poi")));
        filesPanel.Children.Add(new Expander{Header="Original area assets",IsExpanded=false,Content=geometryFields});
        var resourceEditFields=new StackPanel{Spacing=7};
        resourceEditFields.Children.Add(Button("Select listed original",SelectOriginalForEdit));
        resourceEditFields.Children.Add(selectedOriginal);
        resourceEditFields.Children.Add(new TextBlock{Text="Choose your replacement file in the field above. Replacing keeps a verified backup of the previous resource.",TextWrapping=TextWrapping.Wrap,FontSize=12});
        resourceEditFields.Children.Add(Button("Replace selected original",()=>OriginalResourceEdit(false)));
        resourceEditFields.Children.Add(Button("List saved versions",LoadOriginalBackups));
        resourceEditFields.Children.Add(backupVersions);
        resourceEditFields.Children.Add(Button("Restore selected backup",()=>OriginalResourceEdit(true)));
        resourceEditor.Content=resourceEditFields;filesPanel.Children.Add(resourceEditor);
        var exportFields=new StackPanel{Spacing=7};
        exportFields.Children.Add(new TextBlock{Text="Creates a local ZIP of your authored original data only. Share only files you are entitled to redistribute.",TextWrapping=TextWrapping.Wrap,FontSize=12});
        exportFields.Children.Add(Button("Export local mod ZIP",()=>Action("Export local mod ZIP",async()=>PresentResult(await Client.Run("package-authored",resourceId.Text??"")))));
        exportFields.Children.Add(Button("Verify local mod ZIP",()=>Action("Verify local mod ZIP",async()=>PresentResult(await Client.Run("verify-authored-package",resourceId.Text??"")))));
        exportFields.Children.Add(new Separator());
        exportFields.Children.Add(portableZip);
        exportFields.Children.Add(Button("Browse local mod ZIP",BrowsePortableZip));
        exportFields.Children.Add(Button("Import local mod ZIP",()=>Action("Import local mod ZIP",async()=>{
            var result=await Client.Run("import-authored-package",portableZip.Text??"");
            resourceId.Text=result.GetProperty("id").GetString();await RefreshAuthoredPacks(false);PresentResult(result);
        })));
        packExport.Content=exportFields;filesPanel.Children.Add(packExport);

        var archivePanel=Section("Archive tools","Select a reviewed target to export your own files. No installed game files are changed.");
        archivePanel.Children.Add(Button("Preview resources",()=>ProfileAction("stage-assets")));
        var bundleFields=new StackPanel{Spacing=7};
        bundleFields.Children.Add(Button("Export client resources",()=>ProfileAction("export-resources")));
        bundleFields.Children.Add(Button("Verify resource export",()=>ProfileAction("verify-resources")));
        archivePanel.Children.Add(new Expander{Header="Resource bundle",IsExpanded=false,Content=bundleFields});
        archivePanel.Children.Add(new Separator());
        archivePanel.Children.Add(Button("Load staged archive targets",LoadWadTargets));
        archivePanel.Children.Add(stagedWadTargets);
        archivePanel.Children.Add(Button("Build original test WAD",()=>OriginalWadAction(false)));
        archivePanel.Children.Add(Button("Verify original test WAD",()=>OriginalWadAction(true)));
        archivePanel.Children.Add(new Separator());
        var inspectorFields=new StackPanel{Spacing=7};
        inspectorFields.Children.Add(stagedEntryFilter);inspectorFields.Children.Add(stagedEntryCount);inspectorFields.Children.Add(stagedEntries);
        inspectorFields.Children.Add(Button("Inspect original resource",InspectOriginalResource));
        stagedEntryInspector.Content=inspectorFields;archivePanel.Children.Add(stagedEntryInspector);
        archivePanel.Children.Add(new Separator());
        archivePanel.Children.Add(Heading("Inspect a local archive"));
        archivePanel.Children.Add(wadFile);archivePanel.Children.Add(Button("Browse WAD",BrowseWad));
        archivePanel.Children.Add(wadSearch);archivePanel.Children.Add(Button("Search archive",()=>InspectWadPage(false)));
        archivePanel.Children.Add(Button("Next archive page",()=>InspectWadPage(true)));
        archivePanel.Children.Add(Button("Use selected entry name",UseDirectoryEntryName));
        archivePanel.Children.Add(Button("Check staged targets",()=>Action("Check staged archive targets",async()=>{
            if(CurrentProfile is not string profile||stagedWadTargets.SelectedItem is not string target||
                wadTargetWorkspace!=workspace.Text||wadTargetProfile!=profile)
                throw new InvalidOperationException("Load staged archive targets and select one first.");
            var stage=await Client.Run("stage-status",profile);
            if(stage.GetProperty("revision").GetString()!=wadTargetRevision){
                ClearWadTargets();throw new InvalidOperationException("Stage changed; load staged archive targets again.");
            }
            var result=await Client.Run("match-wad",profile,target,wadFile.Text??"");PresentResult(result);
        })));
        archivePanel.Children.Add(Button("Record archive directory",()=>WadReferenceAction(false)));
        archivePanel.Children.Add(Button("Verify archive directory",()=>WadReferenceAction(true)));
        var deliveryFields=new StackPanel{Spacing=7};
        deliveryFields.Children.Add(new TextBlock{Text="Select a staged target above, then choose and review its local base here. Check and build the complete pack in local staging. No installed files are modified.",TextWrapping=TextWrapping.Wrap,FontSize=12});
        AutomationProperties.SetName(clientBasePath,"Explicit local base archive");
        deliveryFields.Children.Add(clientBasePath);
        deliveryFields.Children.Add(Button("Browse client base",BrowseClientBase));
        deliveryFields.Children.Add(Button("Review selected client base",ReviewClientBase));
        deliveryFields.Children.Add(clientBindingSummary);
        checkClientButton=Button("Check complete client pack",()=>ClientPackAction("check"));deliveryFields.Children.Add(checkClientButton);
        buildClientButton=Button("Build reviewed client pack",()=>ClientPackAction("build"));deliveryFields.Children.Add(buildClientButton);
        deliveryFields.Children.Add(clientReceipt);
        AutomationProperties.SetName(clientReceipt,"Completed client pack receipt hash");
        verifyClientButton=Button("Verify completed client pack",()=>ClientPackAction("verify"));deliveryFields.Children.Add(verifyClientButton);
        archivePanel.Children.Insert(archivePanel.Children.IndexOf(stagedWadTargets)+1,new Expander{Header="Complete local client pack",IsExpanded=false,Content=deliveryFields});

        taskPages.ItemsSource=new[]{Page("Stage",stagePanel),Page("Packs",packPanel),Page("Files",filesPanel),Page("WAD",archivePanel)};
        taskPages.SelectedIndex=0;AutomationProperties.SetName(taskPages,"Workbench tasks");
        work.Children.Add(Card(taskPages));

        var main=new Grid{RowDefinitions=new RowDefinitions("Auto,0.4*,Auto,Auto,1.6*"),RowSpacing=7};
        main.RowDefinitions[1].MinHeight=44;
        var modHeading=Heading("Packages");main.Children.Add(modHeading);
        main.Children.Add(mods);Grid.SetRow(mods,1);
        var buttons=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var b in new[]{Button("Add folder",AddFolder),Button("Enable",()=>ModAction("enable")),Button("Disable",()=>ModAction("disable")),Button("Review edits",()=>ModAction("refresh")),Button("Remove",()=>ModAction("remove"))}) {
            b.Margin=new Thickness(0,0,6,6);buttons.Children.Add(b);
        }
        main.Children.Add(buttons);Grid.SetRow(buttons,2);
        var dh=Heading("Latest result");main.Children.Add(dh);Grid.SetRow(dh,3);
        var resultPanel=new Grid { RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto"),RowSpacing=6 };
        resultRows.ItemTemplate=new FuncDataTemplate<string>((item,_)=>new TextBlock{Text=item,TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Stretch});
        ScrollViewer.SetHorizontalScrollBarVisibility(resultRows,Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        resultPanel.Children.Add(resultHeadline);var previewPanel=new StackPanel{Spacing=4};previewPanel.Children.Add(texturePreview);previewPanel.Children.Add(texturePreviewNote);resultPanel.Children.Add(previewPanel);Grid.SetRow(previewPanel,1);resultPanel.Children.Add(resultRows);Grid.SetRow(resultRows,2);
        details.MaxHeight=140;rawResult.Content=details;resultPanel.Children.Add(rawResult);Grid.SetRow(rawResult,3);
        var resultScroll=new ScrollViewer{Content=resultPanel,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        main.Children.Add(resultScroll);Grid.SetRow(resultScroll,4);
        AddGrid(work,Card(main),1);
        root.Children.Add(work);Grid.SetRow(work,3);
        var footer=new StackPanel{Spacing=5,Margin=new Thickness(0,10,0,0)};
        footer.Children.Add(status);
        footer.Children.Add(new TextBlock{Text="Local only · No game, server, or mod process is launched by this workbench.",Foreground=new SolidColorBrush(Color.Parse("#B8B2CA")),FontSize=12,TextWrapping=TextWrapping.Wrap});
        root.Children.Add(footer);Grid.SetRow(footer,4);
        RenderOptions.SetBitmapInterpolationMode(texturePreview,BitmapInterpolationMode.None);
        Content=root;Closed+=(_,_)=>ClearTexturePreview();
        workspace.TextChanged+=(_,_)=>{ClearTexturePreview();latestResult=null;ClearOriginalEdit();ClearWadTargets();authoredPacks.ItemsSource=Array.Empty<string>();authoredPacks.SelectedItem=null;resourceId.Text="";profiles.ItemsSource=Array.Empty<string>();profiles.SelectedItem=null;mods.ItemsSource=Array.Empty<PackageRow>();};
        resourceId.TextChanged+=(_,_)=>{activeAuthorPack.Text=string.IsNullOrWhiteSpace(resourceId.Text)?"No pack selected":"Pack: "+resourceId.Text;if(editPack!=resourceId.Text)ClearOriginalEdit();};
        stagedWadTargets.SelectionChanged+=(_,_)=>{RefreshStagedEntries();ShowSelectedClientBase();};
        clientBasePath.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty&&!showingClientBase)InvalidateEditedClientBase();};
        clientReceipt.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)RefreshClientDeliveryState();};
        RefreshClientDeliveryState();
        workspace.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)InvalidateAuthorReview();};
        resourceId.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)InvalidateAuthorReview();};
        originalEntry.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)InvalidateAuthorReview();};
        authorBasePath.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)InvalidateAuthorReview();};
        authorContribution.PropertyChanged+=(_,e)=>{if(e.Property==TextBox.TextProperty)RefreshAuthorReviewState();};
        RefreshAuthorReviewState();
        stagedEntryFilter.TextChanged+=(_,_)=>RefreshStagedEntries();
        authoredPacks.SelectionChanged+=(_,_)=>{if(authoredPacks.SelectedItem is string id)resourceId.Text=id;};
        profiles.SelectionChanged+=(_,_)=>ClearWadTargets();
        profiles.SelectionChanged+=async (_,_)=>{if(!busy&&CurrentProfile!=null) await Action("Read profile",RefreshMods);};
    }
    static TextBlock Heading(string text)=>new(){Text=text,FontSize=17,FontWeight=FontWeight.SemiBold};
    static Border Card(Control content)=>new(){Child=content,Padding=new Thickness(14),CornerRadius=new CornerRadius(10),Background=new SolidColorBrush(Color.Parse("#282337")),BorderBrush=new SolidColorBrush(Color.Parse("#40354F")),BorderThickness=new Thickness(1)};
    static void AddGrid(Grid grid,Control child,int column){grid.Children.Add(child);Grid.SetColumn(child,column);}
    Button Button(string text,Func<Task> execute) {
        var button=new Button{Content=text,HorizontalAlignment=HorizontalAlignment.Stretch};
        button.Click+=async (_,_)=>await execute();actions.Add(button);return button;
    }
    async Task Action(string label,Func<Task> execute) {
        if(busy)return;busy=true;foreach(var b in actions)b.IsEnabled=false; workspace.IsEnabled=false;profiles.IsEnabled=false;profileName.IsEnabled=false;mods.IsEnabled=false;resourceId.IsEnabled=false;archiveTarget.IsEnabled=false;wadFile.IsEnabled=false;wadSearch.IsEnabled=false;stagedWadTargets.IsEnabled=false;originalFile.IsEnabled=false;originalEntry.IsEnabled=false;conversionMipmaps.IsEnabled=false;authoredPacks.IsEnabled=false;metadataName.IsEnabled=false;metadataVersion.IsEnabled=false;metadataDescription.IsEnabled=false;portableZip.IsEnabled=false;backupVersions.IsEnabled=false;stagedEntries.IsEnabled=false;stagedEntryFilter.IsEnabled=false;clientReceipt.IsEnabled=false;clientBasePath.IsEnabled=false;authorBasePath.IsEnabled=false;authorSoundFit.IsEnabled=false;authorContribution.IsEnabled=false;
        status.Text=label+"…";
        try{await execute();status.Text=label+" complete.";}
        catch(WorkbenchCommandException e) when(e.Result is JsonElement result) {status.Text=label+" failed. "+e.Message;PresentResult(result);}
        catch(Exception e){ClearTexturePreview();latestResult=null;status.Text=label+" failed. "+e.Message;details.Text=e.Message;resultHeadline.Text="Action could not complete.";resultRows.ItemsSource=Array.Empty<string>();rawResult.IsExpanded=true;}
        finally{busy=false;foreach(var b in actions)b.IsEnabled=true;workspace.IsEnabled=true;profiles.IsEnabled=true;profileName.IsEnabled=true;mods.IsEnabled=true;resourceId.IsEnabled=true;archiveTarget.IsEnabled=true;wadFile.IsEnabled=true;wadSearch.IsEnabled=true;stagedWadTargets.IsEnabled=true;originalFile.IsEnabled=true;originalEntry.IsEnabled=true;conversionMipmaps.IsEnabled=true;authoredPacks.IsEnabled=true;metadataName.IsEnabled=true;metadataVersion.IsEnabled=true;metadataDescription.IsEnabled=true;portableZip.IsEnabled=true;backupVersions.IsEnabled=true;stagedEntries.IsEnabled=true;stagedEntryFilter.IsEnabled=true;clientReceipt.IsEnabled=true;clientBasePath.IsEnabled=true;authorBasePath.IsEnabled=true;authorSoundFit.IsEnabled=true;authorContribution.IsEnabled=true;RefreshClientDeliveryState();RefreshAuthorReviewState();}
    }
    void PresentResult(JsonElement result) {
        ClearTexturePreview();latestResult=result.Clone();details.Text=result.ToString();var view=ResultPresentation.From(result);resultHeadline.Text=view.Headline+(view.Rows.Length>500?" First 500 rows shown; full data in technical details.":"");resultRows.ItemsSource=view.Rows.Take(500).ToArray();rawResult.IsExpanded=false;
    }
    void ClearTexturePreview(){
        texturePreview.Source=null;texturePreview.IsVisible=false;texturePreviewNote.IsVisible=false;
        previewBitmap?.Dispose();previewBitmap=null;
    }
    static Bitmap DecodeOriginalDds(byte[] data,int width,int height)
    {
        byte[] pixels=OriginalDdsPixels.Decode(data,width,height);
        var bitmap=new WriteableBitmap(new PixelSize(width,height),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Unpremul);
        try{
            using var fb=bitmap.Lock();
            for(int y=0;y<height;y++)Marshal.Copy(pixels,y*width*4,IntPtr.Add(fb.Address,y*fb.RowBytes),width*4);
            return bitmap;
        }catch{bitmap.Dispose();throw;}
    }
    void ShowOriginalTexturePreview(JsonElement result)
    {
        ClearTexturePreview();
        if(!result.TryGetProperty("texture",out var texture)||texture.GetProperty("headerStatus").GetString()!="header-valid")return;
        string? format=texture.GetProperty("format").GetString();
        if(format is not ("PNG" or "DDS"))return;
        texturePreviewNote.IsVisible=true;
        try{
            int width=texture.GetProperty("width").GetInt32(),height=texture.GetProperty("height").GetInt32();
            long size=result.GetProperty("bytes").GetInt64();
            if(width>2048||height>2048||size>8*1024*1024){texturePreviewNote.Text="Texture is too large for the bounded original-file preview.";return;}
            string file=Path.GetFullPath(result.GetProperty("originalPath").GetString()!);
            string stage=Path.GetFullPath(Path.Combine(workspace.Text??"","staged",result.GetProperty("profile").GetString()!,result.GetProperty("revision").GetString()!,"mods"));
            string relative=Path.GetRelativePath(stage,file);
            if(relative==".."||relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal)||Path.IsPathFullyQualified(relative))
                throw new IOException("Original preview path is outside the selected stage.");
            for(DirectoryInfo? dir=new(Path.GetDirectoryName(file)!);dir!=null;dir=dir.Parent)
                if((dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked preview path.");
            if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)throw new IOException("Linked preview file.");
            byte[] bytes;
            using(var input=File.OpenRead(file)){
                if(input.Length!=size)throw new IOException("Preview file changed.");
                bytes=new byte[(int)size];input.ReadExactly(bytes);
                if(input.ReadByte()!=-1)throw new IOException("Preview file changed.");
            }
            string sha=Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if(sha!=result.GetProperty("sha256").GetString())throw new IOException("Preview file hash changed.");
            using var data=new MemoryStream(bytes,false);
            var bitmap=format=="DDS"?DecodeOriginalDds(bytes,width,height):new Bitmap(data);
            if(bitmap.PixelSize.Width!=width||bitmap.PixelSize.Height!=height){bitmap.Dispose();throw new IOException("Decoded image dimensions differ from the verified header.");}
            previewBitmap=bitmap;texturePreview.Source=bitmap;texturePreview.IsVisible=true;
            texturePreviewNote.Text=$"Original staged {format} preview: {width} x {height}. Not a native game render.";
        }catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException or InvalidDataException or OverflowException){
            texturePreviewNote.Text="Original texture preview unavailable: "+e.Message;
        }
    }
    async Task BrowseWorkspace() {
        var chosen=await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title="Choose an existing workbench workspace",AllowMultiple=false});
        if(chosen.Count==1&&chosen[0].TryGetLocalPath() is string path) workspace.Text=path;
    }
    void ClearOriginalEdit(){
        editWorkspace=editPack=editEntry=editSha=null;
        backupVersions.ItemsSource=Array.Empty<string>();backupVersions.SelectedItem=null;
        selectedOriginal.Text="List original files and select one to review its current bytes.";
    }
    Task SelectOriginalForEdit()=>Action("Select listed original",()=>{
        if(latestResult is not JsonElement result||!result.TryGetProperty("authoredResources",out var resources)||
            result.GetProperty("id").GetString()!=resourceId.Text||resultRows.SelectedIndex<0||resultRows.SelectedIndex>=resources.GetArrayLength())
            throw new InvalidOperationException("List original files for this pack and select the entry to edit.");
        var entry=resources[resultRows.SelectedIndex];
        ClearOriginalEdit();editWorkspace=workspace.Text;editPack=resourceId.Text;editEntry=entry.GetProperty("entry").GetString();editSha=entry.GetProperty("sha256").GetString();
        selectedOriginal.Text="Selected: "+editEntry+"\nCurrent SHA-256: "+editSha;
        return Task.CompletedTask;
    });
    void RequireOriginalSelection(){
        if(editWorkspace!=workspace.Text||editPack!=resourceId.Text||editEntry==null||editSha==null)
            throw new InvalidOperationException("List original files and select the entry first.");
    }
    Task LoadOriginalBackups()=>Action("List saved versions",async()=>{
        RequireOriginalSelection();
        var result=await Client.Run("list-resource-versions",editPack!,editEntry!);
        backupVersions.ItemsSource=result.GetProperty("versions").EnumerateArray().Select(v=>v.GetProperty("sha256").GetString()!).ToArray();
        backupVersions.SelectedItem=null;PresentResult(result);
    });
    Task OriginalResourceEdit(bool restore)=>Action(restore?"Restore selected backup":"Replace selected original",async()=>{
        RequireOriginalSelection();
        JsonElement result;
        if(restore){
            if(backupVersions.SelectedItem is not string backup)throw new InvalidOperationException("List and select a verified backup.");
            result=await Client.Run("restore-original-resource",editPack!,editEntry!,editSha!,backup);
        }else result=await Client.Run("replace-original-resource",editPack!,originalFile.Text??"",editEntry!,editSha!);
        editSha=result.GetProperty("sha256").GetString();
        selectedOriginal.Text="Selected: "+editEntry+"\nCurrent SHA-256: "+editSha;
        backupVersions.ItemsSource=Array.Empty<string>();backupVersions.SelectedItem=null;PresentResult(result);
    });
    async Task UseDirectoryEntryName()=>await Action("Use selected entry name",async()=>{
        if(latestResult is not JsonElement result||!result.TryGetProperty("matched",out _)||wadFile.Text!=previousWad||
            resultRows.SelectedIndex<0)
            throw new InvalidOperationException("Search a local archive and select an entry from the results.");
        if(result.GetProperty("ambiguousNames").GetInt32()!=0)
            throw new InvalidOperationException("The local archive directory has ambiguous names; choose an unambiguous reference.");
        var entries=result.GetProperty("entries");int selected=resultRows.SelectedIndex;
        if(selected>=entries.GetArrayLength()||!entries[selected].GetProperty("safeRelativePath").GetBoolean())
            throw new InvalidOperationException("The selected archive entry is not a safe relative path.");
        if(string.IsNullOrWhiteSpace(resourceId.Text))throw new InvalidOperationException("Choose your authored pack in Packs first.");
        var pack=await Client.Run("read-authored",resourceId.Text);
        string? target=pack.GetProperty("target").GetString();
        if(string.IsNullOrEmpty(target)||!string.Equals(Path.GetFileName(target),Path.GetFileName(wadFile.Text),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The authored pack target does not match the selected archive filename.");
        originalEntry.Text=entries[selected].GetProperty("entry").GetString()!.Replace('\\','/');
        taskPages.SelectedIndex=2;
        resultHeadline.Text="Entry name selected. Choose your own original file in Files.";
    });
    async Task LoadMetadata()=>await Action("Load pack details",async()=>{
        metadataWorkspace=metadataId=metadataHash=null;
        var result=await Client.Run("read-authored",resourceId.Text??"");
        metadataName.Text=result.GetProperty("name").GetString();
        metadataVersion.Text=result.GetProperty("version").GetString();
        metadataDescription.Text=result.GetProperty("description").GetString();
        metadataWorkspace=workspace.Text;metadataId=resourceId.Text;metadataHash=result.GetProperty("sha256").GetString();
        PresentResult(result);
    });
    async Task SaveMetadata()=>await Action("Save pack details",async()=>{
        if(metadataWorkspace!=workspace.Text||metadataId!=resourceId.Text||metadataHash==null)
            throw new InvalidOperationException("Load details for this pack first.");
        var result=await Client.Run("edit-authored",metadataId!,metadataVersion.Text??"",metadataName.Text??"",metadataDescription.Text??"",metadataHash);
        metadataHash=result.GetProperty("sha256").GetString();PresentResult(result);
    });
    async Task RefreshAuthoredPacks(bool present) {
        var result=await Client.Run("list-authored");
        var ids=result.GetProperty("packs").EnumerateArray().Where(p=>p.GetProperty("valid").GetBoolean())
            .Select(p=>p.GetProperty("id").GetString()!).ToArray();
        string? preferred=resourceId.Text;
        authoredPacks.ItemsSource=ids;
        if(ids.Contains(preferred??""))authoredPacks.SelectedItem=preferred;
        if(present)PresentResult(result);
    }
    async Task BrowsePortableZip() {
        var chosen=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose a trusted local original mod ZIP",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("Portable mod ZIP"){Patterns=["*.zip"]}]});
        if(chosen.Count==1&&chosen[0].TryGetLocalPath() is string path)portableZip.Text=path;
    }
    async Task BrowseOriginalFile() {
        var chosen=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose your original or appropriately licensed resource file",AllowMultiple=false});
        if(chosen.Count==1&&chosen[0].TryGetLocalPath() is string path){
            originalFile.Text=path;
            if(string.IsNullOrWhiteSpace(originalEntry.Text))originalEntry.Text=Path.GetFileName(path);
        }
    }
    async Task BrowseWad() {
        var chosen=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose a local WAD archive",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("WAD archive"){Patterns=["*.wad"]}]});
        if(chosen.Count==1&&chosen[0].TryGetLocalPath() is string path) wadFile.Text=path;
    }
    async Task InspectWadPage(bool next)=>await Action("Inspect archive",async()=>{
        string path=wadFile.Text??"",query=wadSearch.Text??"";
        if(next&&(wadNext==null||path!=previousWad||query!=previousSearch))throw new InvalidOperationException("No next page. Start a new search.");
        var result=await Client.Run("inspect-wad",path,query,(next?wadNext!.Value:0).ToString(System.Globalization.CultureInfo.InvariantCulture));
        previousWad=path; previousSearch=query;
        var page=result.GetProperty("nextOffset"); wadNext=page.ValueKind==JsonValueKind.Number?page.GetInt32():null;
        PresentResult(result);
    });
    void RefreshStagedEntries() {
        string? target=stagedWadTargets.SelectedItem as string;
        string search=stagedEntryFilter.Text??"";
        var matching=knownEntries.Where(e=>e.target==target&&e.entry.Contains(search,StringComparison.OrdinalIgnoreCase)).Select(e=>e.entry).OrderBy(e=>e,StringComparer.Ordinal).ToArray();
        string? previous=stagedEntries.SelectedItem as string;
        string[] choices=matching.Take(500).ToArray();stagedEntries.ItemsSource=choices;
        stagedEntries.SelectedItem=choices.Contains(previous??"")?previous:choices.Length==1?choices[0]:null;
        stagedEntryCount.Text=matching.Length>500?$"{matching.Length} entries; filter to narrow results.":$"{matching.Length} matching entries";
    }
    async Task InspectOriginalResource()=>await Action("Inspect original resource",async()=>{
        if(CurrentProfile is not string profile||stagedWadTargets.SelectedItem is not string target||stagedEntries.SelectedItem is not string entry||
            wadTargetWorkspace!=workspace.Text||wadTargetProfile!=profile||wadTargetRevision==null)
            throw new InvalidOperationException("Load staged archive targets and select an original entry first.");
        var result=await Client.Run("inspect-original",profile,target,entry,wadTargetRevision);PresentResult(result);ShowOriginalTexturePreview(result);
    });
    void ClearWadTargets() {
        knownEntries=[];stagedEntries.ItemsSource=Array.Empty<string>();stagedEntries.SelectedItem=null;stagedEntryCount.Text="Load staged archive targets first.";
        stagedWadTargets.ItemsSource=Array.Empty<string>();stagedWadTargets.SelectedItem=null;
        wadTargetWorkspace=wadTargetProfile=wadTargetRevision=null;
        clientBases.Clear();projectedClientReceipt=null;clientReceipt.Text="";ShowSelectedClientBase();
    }
    async Task LoadWadTargets()=>await Action("Load staged archive targets",async()=>{
        ClearWadTargets();
        if(CurrentProfile is not string profile)throw new InvalidOperationException("Select a profile.");
        var result=await Client.Run("stage-assets",profile); PresentResult(result);
        knownEntries=result.GetProperty("entries").EnumerateArray().Where(x=>x.GetProperty("kind").GetString()=="Wad")
            .Select(x=>(x.GetProperty("target").GetString()!,x.GetProperty("entryPath").GetString()!)).ToArray();
        var targets=knownEntries.Select(x=>x.target)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        if(targets.Length==0)throw new InvalidOperationException("No staged WAD resources. Create and stage an original resource pack.");
        stagedWadTargets.ItemsSource=targets;
        if(targets.Length==1)stagedWadTargets.SelectedItem=targets[0];
        wadTargetWorkspace=workspace.Text;wadTargetProfile=profile;wadTargetRevision=result.GetProperty("revision").GetString();RefreshStagedEntries();RefreshClientDeliveryState();
    });
    async Task WadReferenceAction(bool verify)=>await Action(verify?"Verify archive directory":"Record archive directory",async()=>{
        if(CurrentProfile is not string profile||stagedWadTargets.SelectedItem is not string target||
            wadTargetWorkspace!=workspace.Text||wadTargetProfile!=profile||wadTargetRevision==null)
            throw new InvalidOperationException("Load staged archive targets and select one first.");
        var result=await Client.Run(verify?"verify-wad-reference":"record-wad-reference",profile,target,wadFile.Text??"",wadTargetRevision);
        PresentResult(result);
    });
    async Task BrowseAuthorBase()
    {
        var chosen=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose local archive for target authoring",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("WAD archive"){Patterns=["*.wad"]}]});
        if(chosen.Count==1&&chosen[0].TryGetLocalPath() is string path)authorBasePath.Text=path;
    }
    bool AuthorReviewCurrent()=>authorTargetReview is { } r&&r.Workspace==workspace.Text&&r.Pack==resourceId.Text&&r.BasePath==authorBasePath.Text&&r.Entry==originalEntry.Text;
    void InvalidateAuthorReview(){if(!AuthorReviewCurrent()){authorTargetReview=null;authorContribution.Text="";}RefreshAuthorReviewState();}
    static string ContributionTarget(string entry)
    {
        entry=entry.Replace('\\','/');
        foreach(string suffix in new[]{".lang.patches/",".poi.patches/"})
        {
            int at=entry.IndexOf(suffix,StringComparison.Ordinal);if(at>=0)return entry[..(at+suffix.IndexOf(".patches",StringComparison.Ordinal))];
        }
        return entry.EndsWith(".lang.patch.json",StringComparison.Ordinal)||entry.EndsWith(".poi.patch.json",StringComparison.Ordinal)?entry[..^".patch.json".Length]:entry;
    }
    void RefreshAuthorReviewState()
    {
        bool ready=AuthorReviewCurrent();
        authorTargetSummary.Text=ready?$"Reviewed {authorTargetReview!.Kind} target. Base SHA-256: {authorTargetReview.BaseSha[..12]}…":"Inspect an exact local target first.";
        if(authorNextButton!=null)authorNextButton.IsEnabled=!busy&&ready&&authorTargetReview!.Next!=null;
        if(authorBuildButton!=null)authorBuildButton.IsEnabled=!busy&&ready;
        if(authorPinButton!=null)authorPinButton.IsEnabled=!busy&&ready&&!string.IsNullOrWhiteSpace(authorContribution.Text)&&ContributionTarget(authorContribution.Text!)==authorTargetReview!.Entry.Replace('\\','/');
    }
    Task InspectAuthorTarget(bool next)=>Action("Inspect client target",async()=>{
        string pack=resourceId.Text??"",entry=originalEntry.Text??"",path=authorBasePath.Text??"";
        var old=authorTargetReview;
        if(next&&(!AuthorReviewCurrent()||old!.Next==null))throw new InvalidOperationException("Inspect the exact target before paging.");
        authorTargetReview=null;
        var manifest=await Client.Run("read-authored",pack);
        if(!Path.GetFileName(path).Equals(Path.GetFileName(manifest.GetProperty("target").GetString()),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Local WAD filename must match the selected original pack target.");
        string sha=next?old!.BaseSha:await HashLocalWad(path);
        string kind=Path.GetExtension(entry).ToLowerInvariant() switch{".dds"=>"texture",".wav"=>"sound",".lang"=>"locale",".poi"=>"poi",_=>throw new InvalidOperationException("Choose an existing DDS, WAV, English locale, or POI entry.")};
        string[] args=["inspect-client-"+kind,path,sha,entry];
        if(next)
        {
            string offset=old!.Next!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
            args=kind=="locale"?[..args,"",offset]:[..args,offset];
        }
        var result=await Client.Run(args);var target=result.GetProperty("target");
        int? cursor=target.TryGetProperty("NextOffset",out var value)&&value.ValueKind==JsonValueKind.Number?value.GetInt32():null;
        if(target.GetProperty("BaseSha256").GetString()!=sha)throw new IOException("Target review did not match the exact local archive.");
        authorTargetReview=new(workspace.Text??"",pack,path,entry,sha,kind,cursor);
        PresentResult(result);
    });
    Task AuthorMatchingResource()=>Action("Author matching client resource",async()=>{
        if(!AuthorReviewCurrent())throw new InvalidOperationException("Inspect the exact existing client target first.");
        var review=authorTargetReview!;
        string file=originalFile.Text??"";
        if(await HashLocalWad(review.BasePath)!=review.BaseSha){authorTargetReview=null;throw new IOException("Local WAD changed; inspect target again.");}
        var result=review.Kind switch{
            "texture"=>await Client.Run("convert-client-png",review.Pack,file,review.BasePath,review.BaseSha,review.Entry),
            "sound"=>await Client.Run("convert-client-wav",review.Pack,file,review.BasePath,review.BaseSha,review.Entry,authorSoundFit.SelectedItem as string??"exact"),
            "locale"=>await Client.Run("add-client-locale-record",review.Pack,file,review.Entry),
            "poi"=>await Client.Run("add-client-poi-marker",review.Pack,file,review.Entry),
            _=>throw new InvalidOperationException("Unsupported target kind.")};
        authorContribution.Text=result.GetProperty("entry").GetString();
        PresentResult(result);
    });
    Task PinAuthorContribution()=>Action("Pin reviewed original entry",async()=>{
        if(!AuthorReviewCurrent()||ContributionTarget(authorContribution.Text??"")!=authorTargetReview!.Entry.Replace('\\','/'))
            throw new InvalidOperationException("Inspect the same base entry and choose its authored contribution first.");
        var review=authorTargetReview!;
        var result=await Client.Run("pin-client-resource",review.Pack,review.BasePath,review.BaseSha,authorContribution.Text??"");
        PresentResult(result);
    });
    Task BuildOriginalAreaAsset(string command)=>Action("Build original area asset",async()=>PresentResult(await Client.Run(command,resourceId.Text??"",originalFile.Text??"",originalEntry.Text??"")));
    async Task BrowseClientBase()
    {
        var chosen=await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions{Title="Choose local base for selected WAD",AllowMultiple=false,FileTypeFilter=[new FilePickerFileType("WAD archive"){Patterns=["*.wad"]}]});
        if(chosen.Count==1&&chosen[0].TryGetLocalPath() is string path)clientBasePath.Text=path;
    }
    void ShowSelectedClientBase()
    {
        showingClientBase=true;
        try{clientBasePath.Text=stagedWadTargets.SelectedItem is string target&&clientBases.TryGetValue(target,out var binding)?binding.Path:"";}
        finally{showingClientBase=false;}
        RefreshClientDeliveryState();
    }
    void InvalidateEditedClientBase()
    {
        if(stagedWadTargets.SelectedItem is string target&&clientBases.TryGetValue(target,out var binding)&&binding.Path!=clientBasePath.Text)
        {
            clientBases.Remove(target);projectedClientReceipt=null;
        }
        RefreshClientDeliveryState();
    }
    string[] CurrentClientTargets()=>knownEntries.Select(e=>e.target).Distinct(StringComparer.Ordinal).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    static bool ShaText(string? text)=>text!=null&&text.Length==64&&text.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    void RefreshClientDeliveryState()
    {
        var targets=CurrentClientTargets();
        bool loaded=wadTargetRevision!=null&&wadTargetWorkspace==workspace.Text&&wadTargetProfile==CurrentProfile&&targets.Length>0;
        bool ready=loaded&&targets.Length<=16&&targets.All(t=>clientBases.ContainsKey(t));
        clientBindingSummary.Text=!loaded?"Load staged archive targets first.":
            $"{clientBases.Count}/{targets.Length} local bases reviewed."+(projectedClientReceipt!=null?" Projected receipt ready; build is enabled.":" Check the complete pack before building.");
        if(checkClientButton!=null)checkClientButton.IsEnabled=!busy&&ready;
        if(buildClientButton!=null)buildClientButton.IsEnabled=!busy&&ready&&projectedClientReceipt!=null;
        if(verifyClientButton!=null)verifyClientButton.IsEnabled=!busy&&loaded&&ShaText(clientReceipt.Text?.Trim());
    }
    async Task<(string Profile,string Revision)> CurrentClientStage()
    {
        if(CurrentProfile is not string profile||wadTargetWorkspace!=workspace.Text||wadTargetProfile!=profile||wadTargetRevision==null)
            throw new InvalidOperationException("Load staged archive targets for this profile.");
        var revision=wadTargetRevision;
        var stage=await Client.Run("stage-status",profile);
        if(stage.GetProperty("revision").GetString()!=revision){ClearWadTargets();throw new InvalidOperationException("Stage changed; reload and review client bases.");}
        return(profile,revision);
    }
    static async Task<string> HashLocalWad(string path)
    {
        if(!Path.IsPathFullyQualified(path)||!Path.GetExtension(path).Equals(".wad",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Choose an explicit local WAD file.");
        for(DirectoryInfo? parent=new(Path.GetDirectoryName(path)!);parent!=null;parent=parent.Parent)
            if(!parent.Exists||(parent.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Missing or linked WAD directory.");
        if(!File.Exists(path)||(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Missing or linked WAD file.");
        await using var stream=File.OpenRead(path);
        if(stream.Length<=0||stream.Length>512L*1024*1024)throw new IOException("Local WAD exceeds the bounded staging size.");
        return Convert.ToHexString(await SHA256.HashDataAsync(stream)).ToLowerInvariant();
    }
    Task ReviewClientBase()=>Action("Review selected client base",async()=>{
        var (profile,revision)=await CurrentClientStage();
        string target=stagedWadTargets.SelectedItem as string??throw new InvalidOperationException("Select a staged WAD target.");
        string path=clientBasePath.Text??"";
        if(!Path.GetFileName(path).Equals(Path.GetFileName(target),StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Local archive filename must match the staged target.");
        projectedClientReceipt=null;clientBases.Remove(target);
        string sha=await HashLocalWad(path);
        string token=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(target.ToUpperInvariant()))).ToLowerInvariant();
        string reference=Path.Combine(Path.GetFullPath(workspace.Text??""),"staged",profile,revision,"wad-reference-"+token+".json");
        bool exists=File.Exists(reference)||Directory.Exists(reference);
        var result=await Client.Run(exists?"verify-wad-reference":"record-wad-reference",profile,target,path,revision);
        if(await HashLocalWad(path)!=sha)throw new IOException("Local WAD changed during review.");
        clientBases[target]=(path,sha);
        PresentResult(JsonSerializer.SerializeToElement(new{reviewedClientBase=true,target,localPath=path,baseSha256=sha,revision,
            scope="Reviewed local source identity and directory reference; complete pack validation is still required."}));
    });
    Task ClientPackAction(string mode)=>Action(mode switch{"check"=>"Check client pack","build"=>"Build reviewed client pack",_=>"Verify completed client pack"},async()=>{
        var (profile,revision)=await CurrentClientStage();
        if(mode=="verify")
        {
            string receipt=clientReceipt.Text?.Trim()??"";
            if(!ShaText(receipt))throw new InvalidOperationException("Enter a completed pack receipt SHA-256.");
            PresentResult(await Client.Run("verify-client-pack",profile,revision,receipt));return;
        }
        InvalidateEditedClientBase();
        string[] targets=CurrentClientTargets();
        if(targets.Length==0||targets.Length>16||targets.Any(t=>!clientBases.ContainsKey(t)))
            throw new InvalidOperationException("Review an explicit local base for every staged archive.");
        string[] args=[mode=="check"?"check-client-pack":"build-client-pack",profile,revision,..targets.SelectMany(t=>new[]{t,clientBases[t].Path,clientBases[t].Sha})];
        if(mode=="check")
        {
            projectedClientReceipt=null;
            var result=await Client.Run(args);
            string? sha=result.GetProperty("receiptSha256").GetString();
            if(!ShaText(sha)||!result.GetProperty("projected").GetBoolean())throw new IOException("Unexpected preflight receipt.");
            projectedClientReceipt=sha;PresentResult(result);
        }
        else
        {
            string expected=projectedClientReceipt??throw new InvalidOperationException("Check the complete pack first.");
            projectedClientReceipt=null;
            var result=await Client.Run([..args,"--expected-receipt",expected]);
            if(result.GetProperty("receiptSha256").GetString()!=expected)throw new IOException("Completed receipt differs from reviewed projection.");
            clientReceipt.Text=expected;PresentResult(result);
        }
    });
    async Task OriginalWadAction(bool verify)=>await Action(verify?"Verify original test WAD":"Build original test WAD",async()=>{
        if(CurrentProfile is not string profile||stagedWadTargets.SelectedItem is not string target||
            wadTargetWorkspace!=workspace.Text||wadTargetProfile!=profile)
            throw new InvalidOperationException("Load staged archive targets and select one first.");
        var stage=await Client.Run("stage-status",profile);
        if(stage.GetProperty("revision").GetString()!=wadTargetRevision){
            ClearWadTargets();throw new InvalidOperationException("Stage changed; load staged archive targets again.");
        }
        var result=await Client.Run(verify?"verify-wad":"build-wad",profile,target,wadTargetRevision!);
        PresentResult(result);
    });
    async Task RefreshProfiles()=>await RefreshProfiles(CurrentProfile);
    async Task RefreshProfiles(string? preferred) {
        var result=await Client.Run("list");
        var values=result.EnumerateArray().Select(x=>x.GetString()!).ToArray();
        profiles.ItemsSource=values;
        profiles.SelectedItem=values.Contains(preferred??"")?preferred:values.FirstOrDefault();
        await RefreshMods();
    }
    async Task RefreshMods() {
        if(CurrentProfile is not string profile){mods.ItemsSource=Array.Empty<PackageRow>();return;}
        var result=await Client.Run("show",profile);
        mods.ItemsSource=result.GetProperty("Current").EnumerateArray().Select(x=>new PackageRow(x.GetProperty("Id").GetString()!,x.GetProperty("Version").GetString()!,x.GetProperty("Enabled").GetBoolean(),x.GetProperty("Folder").GetString()!)).ToArray();
    }
    async Task ProfileAction(string command)=>await Action(command,async()=>{
        if(CurrentProfile is not string profile)throw new InvalidOperationException("Select a profile.");
        var result=await Client.Run(command,profile);if(command is "stage" or "stage-rollback")ClearWadTargets();PresentResult(result);await RefreshMods();
    });
    async Task ModAction(string command)=>await Action(command,async()=>{
        if(CurrentProfile is not string profile||CurrentMod is not PackageRow mod)throw new InvalidOperationException("Select a package.");
        var result=await Client.Run(command,profile,mod.Id);PresentResult(result);await RefreshMods();
    });
    async Task ClickHeadless(string label) {
        var button=actions.Single(b=>b.Content?.ToString()==label);
        if(actionPages.TryGetValue(button,out var page)) {
            taskPages.SelectedItem=page; Dispatcher.UIThread.RunJobs();
            if(taskPages.SelectedItem!=page)throw new IOException("Task page selection failed.");
        }
        if(actionExpanders.TryGetValue(button,out var expander)){expander.IsExpanded=true;Dispatcher.UIThread.RunJobs();}
        button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        while(busy) await Task.Delay(10);
        if(status.Text?.Contains("failed",StringComparison.OrdinalIgnoreCase)==true)
            throw new IOException(status.Text);
    }

    internal void SelectHeadlessTask(string label) {
        var page=taskPages.Items.OfType<TabItem>().Single(t=>(t.Header as TextBlock)?.Text==label);
        taskPages.SelectedItem=page;Dispatcher.UIThread.RunJobs();Measure(new Size(Width,Height));Arrange(new Rect(0,0,Width,Height));
        if(taskPages.SelectedItem!=page)throw new IOException("Task page selection failed.");
    }
    internal async Task RunHeadlessWorkflow(string path,string package,string? archive,string? previewResource,string? previewDds,string? previewBc) {
        workspace.Text=path;
        await ClickHeadless("Initialize");
        profileName.Text="demo-profile"; await ClickHeadless("Create profile");
        if(CurrentProfile!="demo-profile") throw new IOException("Profile selection failed.");
        await AddFolderPath("demo-profile",package);
        if(status.Text?.Contains("failed",StringComparison.OrdinalIgnoreCase)==true) throw new IOException(status.Text);
        mods.SelectedIndex=0;
        await ClickHeadless("Enable");
        var row=(mods.ItemsSource as PackageRow[])?.Single();
        if(row?.Enabled!=true) throw new IOException("UI did not refresh enabled package.");
        await ClickHeadless("Verify plan");
        if(!resultHeadline.Text!.Contains("Plan valid"))throw new IOException("Plan summary missing.");
        await ClickHeadless("Stage copy");
        using var staged=JsonDocument.Parse(details.Text??"");
        var rev=staged.RootElement.GetProperty("revision").GetString();
        await ClickHeadless("Compare profile and stage");
        using(var comparison=JsonDocument.Parse(details.Text??""))if(!comparison.RootElement.GetProperty("matchesStage").GetBoolean()||!comparison.RootElement.GetProperty("sourceReady").GetBoolean()||!resultHeadline.Text!.Contains("matches"))throw new IOException("Stage comparison failed.");
        await ClickHeadless("Workspace storage");
        using(var storage=JsonDocument.Parse(details.Text??""))if(storage.RootElement.GetProperty("totalOwnedBytes").GetInt64()<=0||!resultHeadline.Text!.Contains("Workspace storage"))throw new IOException("Workspace storage summary failed.");
        await ClickHeadless("Export loader plan");
        using(var config=JsonDocument.Parse(details.Text??""))
            if(config.RootElement.GetProperty("plan").GetProperty("settings").GetProperty("Enabled").GetString()!="false")
                throw new IOException("Loader plan was not disabled.");
        await ClickHeadless("Preview resources");
        using(var assets=JsonDocument.Parse(details.Text??""))
            if(!assets.RootElement.GetProperty("valid").GetBoolean()||assets.RootElement.GetProperty("revision").GetString()!=rev)
                throw new IOException("Resource preview was not bound to the selected stage.");
        mods.SelectedIndex=0;
        await ClickHeadless("Disable"); await ClickHeadless("Stage copy");
        using(var empty=JsonDocument.Parse(details.Text??""))
            if(empty.RootElement.GetProperty("packageCount").GetInt32()!=0) throw new IOException("Empty stage not selected.");
        await ClickHeadless("Restore prior stage");
        using(var restored=JsonDocument.Parse(details.Text??""))
            if(restored.RootElement.GetProperty("revision").GetString()!=rev) throw new IOException("Restore prior stage failed.");
        await ClickHeadless("Undo profile change");
        resourceId.Text="my-resources"; archiveTarget.Text="GameData/Root.wad"; await ClickHeadless("Create pack folder");
        string authoredFolder;
        using(var created=JsonDocument.Parse(details.Text??"")) {
            authoredFolder=created.RootElement.GetProperty("folder").GetString()!;
            if(!File.Exists(Path.Combine(authoredFolder,"spiralmod.json"))) throw new IOException("Resource pack was not created.");
        }
        string originalInput=Path.Combine(path,"headless-original.txt");
        File.WriteAllText(originalInput,"Original headless test resource.");
        originalFile.Text=originalInput;originalEntry.Text="original.txt";
        await ClickHeadless("Add original resource");
        using(var imported=JsonDocument.Parse(details.Text??"")){
            if(imported.RootElement.GetProperty("resourcePath").GetString()!=Path.Combine(authoredFolder,"assets","original.txt")||
                !resultHeadline.Text!.Contains("Original resource added"))throw new IOException("Original resource import failed.");
        }
        await ClickHeadless("List original files");
        using(var inventory=JsonDocument.Parse(details.Text??""))if(inventory.RootElement.GetProperty("authoredResources").GetArrayLength()!=1||!resultHeadline.Text!.Contains("original authored"))throw new IOException("Authored resource inventory failed.");
        resourceEditor.IsExpanded=true;resultRows.SelectedIndex=0;await ClickHeadless("Select listed original");
        string replacementInput=Path.Combine(path,"headless-replacement.txt");File.WriteAllText(replacementInput,"Replacement original test data.");
        originalFile.Text=replacementInput;await ClickHeadless("Replace selected original");
        if(File.ReadAllText(Path.Combine(authoredFolder,"assets","original.txt"))!="Replacement original test data.")throw new IOException("Original replacement failed.");
        await ClickHeadless("List saved versions");
        backupVersions.SelectedIndex=0;await ClickHeadless("Restore selected backup");
        if(File.ReadAllText(Path.Combine(authoredFolder,"assets","original.txt"))!="Original headless test resource.")throw new IOException("Original backup restoration failed.");
        await ClickHeadless("Find authored packs");
        if(!(authoredPacks.ItemsSource as string[]??[]).Contains("my-resources"))throw new IOException("Authored pack inventory failed.");
        authoredPacks.SelectedItem="my-resources";await ClickHeadless("Add pack to profile");
        if((mods.ItemsSource as PackageRow[])?.Single(row=>row.Id=="my-resources").Enabled!=false)throw new IOException("Authored pack must start disabled.");
        mods.SelectedItem=(mods.ItemsSource as PackageRow[])?.Single(row=>row.Id=="my-resources");
        await ClickHeadless("Enable"); await ClickHeadless("Stage copy"); await ClickHeadless("Export client resources");
        using(var bundle=JsonDocument.Parse(details.Text??""))
            if(bundle.RootElement.GetProperty("resources").GetInt32()!=2||!File.Exists(bundle.RootElement.GetProperty("bundlePath").GetString())) throw new IOException("Client resource export failed.");
        await ClickHeadless("Verify resource export");
        using(var verified=JsonDocument.Parse(details.Text??"")) if(!verified.RootElement.GetProperty("valid").GetBoolean()) throw new IOException("Resource export was not verified.");
        await ClickHeadless("Load staged archive targets");
        if(stagedWadTargets.SelectedItem as string!="GameData/Root.wad")throw new IOException("Staged archive target selection failed.");
        stagedEntryInspector.IsExpanded=true;stagedEntryFilter.Text="original.txt";RefreshStagedEntries();
        if(stagedEntries.SelectedItem as string!="original.txt")throw new IOException("Original resource filter did not select the staged entry.");
        await ClickHeadless("Inspect original resource");
        using(var inspected=JsonDocument.Parse(details.Text??""))if(inspected.RootElement.GetProperty("texture").GetProperty("headerStatus").GetString()!="not-inspected"||!resultHeadline.Text!.Contains("TXT"))throw new IOException("Original resource inspection failed.");
        await ClickHeadless("Build original test WAD");
        string archiveHash;
        using(var built=JsonDocument.Parse(details.Text??"")){
            if(!File.Exists(built.RootElement.GetProperty("archivePath").GetString())||built.RootElement.GetProperty("resources").GetInt32()!=2)
                throw new IOException("Original WAD export failed.");
            archiveHash=built.RootElement.GetProperty("sha256").GetString()!;
        }
        await ClickHeadless("Verify original test WAD");
        using(var verifiedWad=JsonDocument.Parse(details.Text??""))
            if(verifiedWad.RootElement.GetProperty("sha256").GetString()!=archiveHash||!resultHeadline.Text!.Contains("original mod resources"))
                throw new IOException("Original WAD verification result mismatch.");
        if(archive!=null) {
            wadFile.Text=archive;wadSearch.Text=".dds";await ClickHeadless("Search archive");
            using(var firstPage=JsonDocument.Parse(details.Text??"")) if(firstPage.RootElement.GetProperty("entries").GetArrayLength()!=200||(resultRows.ItemsSource as string[])?.Length!=200) throw new IOException("Archive first page mismatch.");
            resultRows.SelectedIndex=0;await ClickHeadless("Use selected entry name");
            if(originalEntry.Text!="Original/texture0000.dds"||taskPages.SelectedIndex!=2)throw new IOException("Archive entry-to-authoring selection failed.");
            await ClickHeadless("Next archive page");
            using(var lastPage=JsonDocument.Parse(details.Text??"")) if(lastPage.RootElement.GetProperty("entries").GetArrayLength()!=1) throw new IOException("Archive last page mismatch.");
            await ClickHeadless("Check staged targets");
            using(var matched=JsonDocument.Parse(details.Text??"")) if(!matched.RootElement.GetProperty("valid").GetBoolean()||matched.RootElement.GetProperty("newEntries").GetInt32()!=2||!resultHeadline.Text!.Contains("2 new names",StringComparison.Ordinal)) throw new IOException("Target matching result mismatch.");
            await ClickHeadless("Record archive directory");await ClickHeadless("Verify archive directory");
            using(var reference=JsonDocument.Parse(details.Text??""))if(!reference.RootElement.GetProperty("valid").GetBoolean()||!resultHeadline.Text!.Contains("directory matches"))throw new IOException("Archive directory reference verification failed.");
        }
        // Metadata changes and file additions preserve the reviewed stage.
        metadataEditor.IsExpanded=true;await ClickHeadless("Load pack details");
        metadataName.Text="My Original Pack";metadataVersion.Text="0.2.0";metadataDescription.Text="Original test pack with editable metadata.";
        await ClickHeadless("Save pack details");
        using(var meta=JsonDocument.Parse(details.Text??""))
            if(meta.RootElement.GetProperty("version").GetString()!="0.2.0"||meta.RootElement.GetProperty("name").GetString()!="My Original Pack")
                throw new IOException("Authored pack metadata edit failed.");
        string secondInput=Path.Combine(path,"headless-second.txt");File.WriteAllText(secondInput,"Second original resource.");
        originalFile.Text=secondInput;originalEntry.Text="second.txt";await ClickHeadless("Add original resource");
        mods.SelectedItem=(mods.ItemsSource as PackageRow[])?.Single(row=>row.Id=="my-resources");
        packExport.IsExpanded=true;await ClickHeadless("Export local mod ZIP");
        string portableHash,portablePath,packageHash;
        using(var portable=JsonDocument.Parse(details.Text??"")){
            if(!File.Exists(portable.RootElement.GetProperty("packagePath").GetString())||!resultHeadline.Text!.Contains("Portable mod ZIP"))throw new IOException("Portable mod ZIP export failed.");
            portableHash=portable.RootElement.GetProperty("sha256").GetString()!;portablePath=portable.RootElement.GetProperty("packagePath").GetString()!;packageHash=portable.RootElement.GetProperty("packageSha256").GetString()!;
        }
        await ClickHeadless("Verify local mod ZIP");using(var portable=JsonDocument.Parse(details.Text??""))if(portable.RootElement.GetProperty("sha256").GetString()!=portableHash)throw new IOException("Portable mod ZIP verification failed.");
        await ClickHeadless("Review edits");
        if((mods.ItemsSource as PackageRow[])?.Single(row=>row.Id=="my-resources").Enabled!=false)
            throw new IOException("Changed original pack was not disabled for review.");
        await ClickHeadless("Load staged archive targets");await ClickHeadless("Verify original test WAD");
        using(var unchanged=JsonDocument.Parse(details.Text??""))
            if(unchanged.RootElement.GetProperty("sha256").GetString()!=archiveHash)throw new IOException("Authored edit changed the existing stage.");
        workspace.Text=Path.Combine(Path.GetDirectoryName(path)!,"receiver-"+Guid.NewGuid().ToString("N"));
        await ClickHeadless("Initialize");portableZip.Text=portablePath;await ClickHeadless("Import local mod ZIP");
        using(var importedPack=JsonDocument.Parse(details.Text??"")){
            if(importedPack.RootElement.GetProperty("packageSha256").GetString()!=packageHash||
                resourceId.Text!="my-resources"||CurrentProfile!=null||!resultHeadline.Text!.Contains("Imported data-only pack"))
                throw new IOException("Portable ZIP import did not preserve the package or isolation.");
        }
        if(previewResource!=null){
            originalFile.Text=previewResource;originalEntry.Text="preview.png";await ClickHeadless("Add original resource");
            originalEntry.Text="converted.dds";conversionMipmaps.IsChecked=true;await ClickHeadless("Convert PNG to new DDS");
            using(var converted=JsonDocument.Parse(details.Text??""))if(converted.RootElement.GetProperty("conversion").GetProperty("width").GetInt32()!=2||converted.RootElement.GetProperty("conversion").GetProperty("mipLevels").GetInt32()!=2||!resultHeadline.Text!.Contains("Converted original PNG"))throw new IOException("Original PNG conversion failed.");
            if(previewDds!=null){originalFile.Text=previewDds;originalEntry.Text="preview.dds";await ClickHeadless("Add original resource");}
            if(previewBc!=null){originalFile.Text=previewBc;originalEntry.Text="bc-preview.dds";await ClickHeadless("Add original resource");}
            profileName.Text="preview-profile";await ClickHeadless("Create profile");await ClickHeadless("Add pack to profile");
            mods.SelectedItem=(mods.ItemsSource as PackageRow[])?.Single(row=>row.Id=="my-resources");
            await ClickHeadless("Enable");await ClickHeadless("Stage copy");await ClickHeadless("Load staged archive targets");
            stagedEntryFilter.Text="preview.png";RefreshStagedEntries();await ClickHeadless("Inspect original resource");
            if(previewBitmap==null||previewBitmap.PixelSize.Width!=2||previewBitmap.PixelSize.Height!=1||!texturePreview.IsVisible)
                throw new IOException("Verified original PNG preview failed.");
            stagedEntryFilter.Text="converted.dds";RefreshStagedEntries();await ClickHeadless("Inspect original resource");
            if(previewBitmap is not WriteableBitmap convertedBitmap||convertedBitmap.PixelSize.Width!=2||convertedBitmap.PixelSize.Height!=1)throw new IOException("Converted original DDS preview failed.");
            using(var convertedPixels=convertedBitmap.Lock()){
                byte[] convertedRow=new byte[8];Marshal.Copy(convertedPixels.Address,convertedRow,0,8);if(!convertedRow.SequenceEqual(new byte[]{40,30,20,255,30,100,220,255}))throw new IOException("PNG to DDS decoded pixels did not match.");
            }
            if(previewDds!=null){stagedEntryFilter.Text="preview.dds";RefreshStagedEntries();stagedEntries.SelectedItem="preview.dds";await ClickHeadless("Inspect original resource");
                if(previewBitmap is not WriteableBitmap ddsBitmap||ddsBitmap.PixelSize.Width!=2||ddsBitmap.PixelSize.Height!=2||!texturePreview.IsVisible)throw new IOException("Verified original DDS preview failed.");
                using var lockPixels=ddsBitmap.Lock();byte[] firstRow=new byte[8];Marshal.Copy(lockPixels.Address,firstRow,0,firstRow.Length);
                if(!firstRow.SequenceEqual(new byte[]{10,20,230,255,200,70,10,255}))throw new IOException("Decoded DDS channel values differ from the original fixture.");}
            if(previewBc!=null){stagedEntryFilter.Text="bc-preview.dds";RefreshStagedEntries();await ClickHeadless("Inspect original resource");
                if(previewBitmap is not WriteableBitmap bcBitmap||bcBitmap.PixelSize.Width!=4||bcBitmap.PixelSize.Height!=4||!texturePreview.IsVisible)throw new IOException("Verified BC1 DDS preview failed.");
                using var pixels=bcBitmap.Lock();byte[] firstRow=new byte[16];Marshal.Copy(pixels.Address,firstRow,0,16);
                if(!firstRow.SequenceEqual(new byte[]{0,0,255,255,255,0,0,255,85,0,170,255,170,0,85,255}))throw new IOException("Decoded BC1 fixture colors differ.");}
        }
        Console.WriteLine("Workbench desktop buttons, actual bundled CLI, stage plan, disable and rollback passed headlessly.");
    }

    internal async Task RunHeadlessClientDelivery(string path,string package,string firstWad,string secondWad)
    {
        workspace.Text=path;await ClickHeadless("Initialize");
        profileName.Text="client-demo";await ClickHeadless("Create profile");
        await AddFolderPath("client-demo",package);mods.SelectedIndex=0;await ClickHeadless("Enable");
        await ClickHeadless("Stage copy");await ClickHeadless("Load staged archive targets");
        if(checkClientButton?.IsEnabled==true||buildClientButton?.IsEnabled==true)throw new IOException("Unreviewed client pack actions enabled.");
        foreach(string file in new[]{firstWad,secondWad})
        {
            stagedWadTargets.SelectedItem=CurrentClientTargets().Single(t=>Path.GetFileName(t)==Path.GetFileName(file));
            clientBasePath.Text=file;
            await ClickHeadless("Review selected client base");
            if(!resultHeadline.Text!.Contains("base reviewed"))throw new IOException("Local base review presentation failed.");
        }
        if(checkClientButton?.IsEnabled!=true||buildClientButton?.IsEnabled==true)throw new IOException("Preflight prerequisite not enforced.");
        await ClickHeadless("Check complete client pack");
        if(buildClientButton?.IsEnabled!=true||projectedClientReceipt==null||!resultHeadline.Text!.Contains("preflight passed"))
            throw new IOException("Projected receipt review failed.");
        string projection=projectedClientReceipt;
        string stageDir=Path.Combine(path,"staged","client-demo",wadTargetRevision!);
        if(Directory.GetFileSystemEntries(stageDir,"client-resource-pack*").Length!=0)throw new IOException("Read-only preflight created output files.");
        // Moving to a different source path invalidates permission to build.
        clientBasePath.Text=firstWad;
        if(buildClientButton?.IsEnabled==true||checkClientButton?.IsEnabled==true||projectedClientReceipt!=null)throw new IOException("Changed local input retained old review.");
        clientBasePath.Text=secondWad;
        await ClickHeadless("Review selected client base");
        await ClickHeadless("Check complete client pack");
        if(projectedClientReceipt!=projection)throw new IOException("Repeated unchanged preflight differs.");
        await ClickHeadless("Build reviewed client pack");
        using(var built=JsonDocument.Parse(details.Text??""))
        {
            if(built.RootElement.GetProperty("receiptSha256").GetString()!=projection||
                built.RootElement.GetProperty("archives").GetArrayLength()!=2||clientReceipt.Text!=projection)
                throw new IOException("Pack build did not match preflight.");
        }
        if(buildClientButton?.IsEnabled==true||verifyClientButton?.IsEnabled!=true)throw new IOException("Built pack state incorrect.");
        await ClickHeadless("Verify completed client pack");
        if(!resultHeadline.Text!.Contains("Completed client pack verified"))throw new IOException("Completed pack verification presentation failed.");
        await ClickHeadless("Stage copy");
        if(checkClientButton?.IsEnabled==true||buildClientButton?.IsEnabled==true||verifyClientButton?.IsEnabled==true)
            throw new IOException("Stage change did not invalidate reviewed pack actions.");
        Console.WriteLine("Workbench desktop client pack review, preflight, bound build and verification passed headlessly.");
    }

    internal async Task RunHeadlessClientAuthor(string path,string archive,string png,string wav,string locale,string poi)
    {
        workspace.Text=path;await ClickHeadless("Initialize");
        resourceId.Text="client-authored";archiveTarget.Text="GameData/Root.wad";await ClickHeadless("Create pack folder");
        authorBasePath.Text=archive;
        foreach(var (entry,file,headline) in new[]{
            ("Gui/Original.dds",png,"Converted original PNG"),
            ("Sound/Original.wav",wav,"Converted original sound"),
            ("Locale/English/Fixture.lang",locale,"Original locale record"),
            ("Maps/Fixture.poi",poi,"Original POI marker")})
        {
            originalEntry.Text=entry;originalFile.Text=file;
            if(authorBuildButton?.IsEnabled==true||authorTargetReview!=null)throw new IOException("Stale client target review remained enabled.");
            await ClickHeadless("Inspect client target");
            if(authorBuildButton?.IsEnabled!=true||!AuthorReviewCurrent())throw new IOException("Client target review did not enable matching authoring.");
            await ClickHeadless("Author matching client resource");
            if(!resultHeadline.Text!.Contains(headline)||authorPinButton?.IsEnabled!=true)throw new IOException("Client authoring result or pin prerequisite missing.");
            await ClickHeadless("Pin reviewed original entry");
            if(!resultHeadline.Text!.Contains("compatibility pin recorded"))throw new IOException("Client original pin result not shown.");
        }
        profileName.Text="author-demo";await ClickHeadless("Create profile");await ClickHeadless("Add pack to profile");
        mods.SelectedItem=(mods.ItemsSource as PackageRow[])?.Single(r=>r.Id=="client-authored");
        await ClickHeadless("Enable");await ClickHeadless("Stage copy");await ClickHeadless("Load staged archive targets");
        clientBasePath.Text=archive;await ClickHeadless("Review selected client base");await ClickHeadless("Check complete client pack");
        await ClickHeadless("Build reviewed client pack");await ClickHeadless("Verify completed client pack");
        // Separate original-only map pack: it must not enter the existing client replacement profile.
        resourceId.Text="original-area";archiveTarget.Text="GameData/OriginalArea.wad";await ClickHeadless("Create pack folder");
        string originalBcd=Path.Combine(path,"original-bcd.json");
        File.WriteAllText(originalBcd,"{\"schema\":1,\"shapes\":[{\"name\":\"floor\",\"kind\":\"box\",\"material\":\"OriginalStone\",\"position\":[0,0,0],\"categoryFlags\":1,\"collisionFlags\":3,\"size\":[1,1,1]}]}");
        originalFile.Text=originalBcd;originalEntry.Text="Maps/OriginalArea.bcd";await ClickHeadless("Build original BCD geometry");
        if(!resultHeadline.Text!.Contains("BCD static geometry"))throw new IOException("Original BCD result missing.");
        string originalPoi=Path.Combine(path,"original-poi.json");
        File.WriteAllText(originalPoi,"{\"schema\":1,\"zones\":[\"Original Area\"],\"markers\":[{\"id\":\"1\",\"zone\":0,\"templateId\":\"2\",\"position\":[1,2,3]}]}");
        originalFile.Text=originalPoi;originalEntry.Text="Maps/OriginalArea.poi";await ClickHeadless("Build original POI markers");
        if(!resultHeadline.Text!.Contains("POI zone markers"))throw new IOException("Original POI result missing.");
        Console.WriteLine("Workbench desktop target-aware original client authoring, pins, complete delivery and original area assets passed headlessly.");
    }

    Task AddFolderPath(string profile,string path)=>Action("Add package",async()=>{
        var result=await Client.Run("add",profile,path);PresentResult(result);await RefreshMods();
    });
    async Task AddFolder() {
        if(CurrentProfile is not string profile){status.Text="Select a profile first.";return;}
        var chosen=await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title="Choose a mod package folder",AllowMultiple=false});
        if(chosen.Count!=1||chosen[0].TryGetLocalPath() is not string path)return;
        await AddFolderPath(profile,path);
    }
}
