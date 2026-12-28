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

namespace SpiralLoader.Workbench.Desktop;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if(args.Contains("--headless-check")||args.Contains("--headless-workflow")) {
            AppBuilder.Configure<WorkbenchApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing=false }).SetupWithoutStarting();
            var window=new MainWindow { Width=args.Contains("--wide")?1050:760, Height=args.Contains("--wide")?730:540 };
            window.Show(); window.Measure(new Size(window.Width,window.Height)); window.Arrange(new Rect(0,0,window.Width,window.Height));
            if(window.Content is not Grid || window.Bounds.Width<=0) throw new InvalidOperationException("Window layout did not initialize.");
            int workflow=Array.IndexOf(args,"--headless-workflow");
            if(workflow>=0) {
                if(workflow+2>=args.Length) throw new ArgumentException("Headless workflow requires a new local workspace and first-party package directory.");
                int archive=Array.IndexOf(args,"--archive");
                var demo=window.RunHeadlessWorkflow(args[workflow+1],args[workflow+2],archive>=0&&archive+1<args.Length?args[archive+1]:null);
                var until=DateTime.UtcNow.AddMinutes(3);
                while(!demo.IsCompleted&&DateTime.UtcNow<until) {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(10);
                }
                if(!demo.IsCompleted) throw new IOException("Headless workflow timed out.");
                demo.GetAwaiter().GetResult();
            }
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
    readonly TextBox archiveTarget=new(){Watermark="Relative .wad target"};
    readonly TextBox wadFile=new(){Watermark="Local WAD file"};
    readonly TextBox wadSearch=new(){Watermark="Search entry names"};
    readonly ComboBox stagedWadTargets=new(){HorizontalAlignment=HorizontalAlignment.Stretch,PlaceholderText="Select staged archive"};
    string? wadTargetWorkspace,wadTargetProfile,wadTargetRevision;
    int? wadNext; string? previousWad,previousSearch;
    readonly ComboBox profiles=new(){MinWidth=130,HorizontalAlignment=HorizontalAlignment.Stretch};
    readonly ListBox mods=new(){MinHeight=48,Background=new SolidColorBrush(Color.Parse("#1C192A"))};
    readonly TextBlock status=new(){Text="Choose or initialize a local workspace. Nothing starts automatically.",TextWrapping=TextWrapping.Wrap};
    readonly TextBlock resultHeadline=new(){Text="Choose an action to inspect a result.",TextWrapping=TextWrapping.Wrap,FontWeight=FontWeight.SemiBold};
    readonly ListBox resultRows=new(){MinHeight=0,MaxHeight=220,Background=new SolidColorBrush(Color.Parse("#1C192A"))};
    readonly Expander rawResult=new(){Header="Technical details / JSON",IsExpanded=false};
    readonly TextBox details=new(){IsReadOnly=true,AcceptsReturn=true,TextWrapping=TextWrapping.Wrap,MinHeight=48};
    readonly List<Button> actions=[];
    bool busy;
    string? CurrentProfile=>profiles.SelectedItem as string;
    PackageRow? CurrentMod=>mods.SelectedItem as PackageRow;
    WorkbenchClient Client=>new(workspace.Text??"");

    public MainWindow()
    {
        Title="SpiralLoader | Mod Workbench"; Width=1050;Height=730;MinWidth=740;MinHeight=520;
        Background=new SolidColorBrush(Color.Parse("#181525"));
        AutomationProperties.SetName(workspace,"Workbench workspace"); AutomationProperties.SetName(profileName,"New profile name"); AutomationProperties.SetName(profiles,"Mod profiles"); AutomationProperties.SetName(mods,"Packages in selected profile"); AutomationProperties.SetName(details,"Latest action result"); AutomationProperties.SetName(resourceId,"Resource pack id"); AutomationProperties.SetName(archiveTarget,"Archive target"); AutomationProperties.SetName(wadFile,"Local WAD file"); AutomationProperties.SetName(wadSearch,"Search archive entries"); AutomationProperties.SetName(resultRows,"Result entries and conflicts"); AutomationProperties.SetName(stagedWadTargets,"Reviewed staged archive target");
        var root=new Grid{Margin=new Thickness(22),RowDefinitions=new RowDefinitions("Auto,Auto,*,Auto")};
        var header=new StackPanel{Spacing=4};
        header.Children.Add(new TextBlock{Text="SPIRALLOADER",FontSize=13,FontWeight=FontWeight.SemiBold,Foreground=new SolidColorBrush(Color.Parse("#C5A76A"))});
        header.Children.Add(new TextBlock{Text="Mod workbench",FontSize=30,FontWeight=FontWeight.SemiBold});
        header.Children.Add(new TextBlock{Text="Build profiles. Review packages. Stage and recover without changing the original game.",TextWrapping=TextWrapping.Wrap,Foreground=new SolidColorBrush(Color.Parse("#B8B2CA"))});
        root.Children.Add(header);Grid.SetRow(header,0);
        var workspaceRow=new Grid{Margin=new Thickness(0,18,0,14),ColumnDefinitions=new ColumnDefinitions("*,Auto,Auto,Auto"),ColumnSpacing=8};
        workspaceRow.Children.Add(workspace);
        AddGrid(workspaceRow,Button("Browse",BrowseWorkspace),1);
        AddGrid(workspaceRow,Button("Initialize",()=>Action("Initialize",async()=>{await Client.Run("init");await RefreshProfiles();})),2);
        AddGrid(workspaceRow,Button("Refresh",()=>Action("Refresh",RefreshProfiles)),3);
        root.Children.Add(workspaceRow);Grid.SetRow(workspaceRow,1);

        var work=new Grid{ColumnDefinitions=new ColumnDefinitions("260,*"),ColumnSpacing=14};
        var sidebar=new StackPanel{Spacing=9,Margin=new Thickness(0,0,8,0)};
        sidebar.Children.Add(Heading("Profiles"));sidebar.Children.Add(profiles);
        var create=new Grid{ColumnDefinitions=new ColumnDefinitions("*,Auto"),ColumnSpacing=6};create.Children.Add(profileName);
        AddGrid(create,Button("Create",()=>Action("Create profile",async()=>{var name=profileName.Text??"";await Client.Run("create",name);await RefreshProfiles(name);})),1);
        sidebar.Children.Add(create);
        sidebar.Children.Add(new Separator());
        sidebar.Children.Add(Heading("Profile actions"));
        sidebar.Children.Add(Button("Verify plan",()=>ProfileAction("plan")));
        sidebar.Children.Add(Button("Stage copy",()=>ProfileAction("stage")));
        sidebar.Children.Add(Button("Stage status",()=>ProfileAction("stage-status")));
        sidebar.Children.Add(Button("Export loader plan",()=>ProfileAction("stage-config")));
        sidebar.Children.Add(Button("Preview resources",()=>ProfileAction("stage-assets")));
        sidebar.Children.Add(Button("Export client resources",()=>ProfileAction("export-resources")));
        sidebar.Children.Add(Button("Verify resource export",()=>ProfileAction("verify-resources")));
        sidebar.Children.Add(Button("Undo profile change",()=>ProfileAction("rollback")));
        sidebar.Children.Add(Button("Restore prior stage",()=>ProfileAction("stage-rollback")));
        sidebar.Children.Add(new Separator());
        sidebar.Children.Add(Heading("Create a resource pack"));
        sidebar.Children.Add(resourceId); sidebar.Children.Add(archiveTarget);
        sidebar.Children.Add(Button("Create pack folder",()=>Action("Create resource pack",async()=>{ var result=await Client.Run("create-resource",resourceId.Text??"",archiveTarget.Text??""); PresentResult(result); })));
        sidebar.Children.Add(new Separator());
        sidebar.Children.Add(Heading("Original resource archive"));
        sidebar.Children.Add(new TextBlock{Text="Only your staged mod files, never a replacement for a game archive.",TextWrapping=TextWrapping.Wrap,FontSize=12});
        sidebar.Children.Add(Button("Load staged archive targets",LoadWadTargets));
        sidebar.Children.Add(stagedWadTargets);
        sidebar.Children.Add(Button("Build original test WAD",()=>OriginalWadAction(false)));
        sidebar.Children.Add(Button("Verify original test WAD",()=>OriginalWadAction(true)));
        sidebar.Children.Add(new Separator());
        sidebar.Children.Add(Heading("Inspect a local archive"));
        sidebar.Children.Add(wadFile); sidebar.Children.Add(Button("Browse WAD",BrowseWad));
        sidebar.Children.Add(wadSearch); sidebar.Children.Add(Button("Search archive",()=>InspectWadPage(false)));
        sidebar.Children.Add(Button("Next archive page",()=>InspectWadPage(true)));
        sidebar.Children.Add(Button("Check staged targets",()=>Action("Check staged archive targets",async()=>{
            if(CurrentProfile is not string profile) throw new InvalidOperationException("Select a staged profile.");
            var result=await Client.Run("match-wad",profile,archiveTarget.Text??"",wadFile.Text??""); PresentResult(result);
        })));
        var sideScroll=new ScrollViewer{Content=sidebar,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        work.Children.Add(Card(sideScroll));
        var main=new Grid{RowDefinitions=new RowDefinitions("Auto,0.7*,Auto,Auto,1.3*"),RowSpacing=7};
        var modHeading=Heading("Packages");main.Children.Add(modHeading);
        main.Children.Add(mods);Grid.SetRow(mods,1);
        var buttons=new WrapPanel{Orientation=Orientation.Horizontal};
        foreach(var b in new[]{Button("Add folder",AddFolder),Button("Enable",()=>ModAction("enable")),Button("Disable",()=>ModAction("disable")),Button("Refresh reviewed bytes",()=>ModAction("refresh")),Button("Remove",()=>ModAction("remove"))}) {
            b.Margin=new Thickness(0,0,6,6);buttons.Children.Add(b);
        }
        main.Children.Add(buttons);Grid.SetRow(buttons,2);
        var dh=Heading("Latest result");main.Children.Add(dh);Grid.SetRow(dh,3);
        var resultPanel=new Grid { RowDefinitions=new RowDefinitions("Auto,*,Auto"),RowSpacing=6 };
        resultRows.ItemTemplate=new FuncDataTemplate<string>((item,_)=>new TextBlock{Text=item,TextWrapping=TextWrapping.Wrap,HorizontalAlignment=HorizontalAlignment.Stretch});
        ScrollViewer.SetHorizontalScrollBarVisibility(resultRows,Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        resultPanel.Children.Add(resultHeadline);resultPanel.Children.Add(resultRows);Grid.SetRow(resultRows,1);
        details.MaxHeight=140;rawResult.Content=details;resultPanel.Children.Add(rawResult);Grid.SetRow(rawResult,2);
        var resultScroll=new ScrollViewer{Content=resultPanel,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,VerticalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Auto};
        main.Children.Add(resultScroll);Grid.SetRow(resultScroll,4);
        AddGrid(work,Card(main),1);
        root.Children.Add(work);Grid.SetRow(work,2);
        var footer=new StackPanel{Spacing=5,Margin=new Thickness(0,14,0,0)};
        footer.Children.Add(status);
        footer.Children.Add(new TextBlock{Text="Local only · No game, server, or mod process is launched by this workbench.",Foreground=new SolidColorBrush(Color.Parse("#B8B2CA")),FontSize=12,TextWrapping=TextWrapping.Wrap});
        root.Children.Add(footer);Grid.SetRow(footer,3);
        Content=root;
        workspace.TextChanged+=(_,_)=>ClearWadTargets();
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
        if(busy)return;busy=true;foreach(var b in actions)b.IsEnabled=false; workspace.IsEnabled=false;profiles.IsEnabled=false;profileName.IsEnabled=false;mods.IsEnabled=false;resourceId.IsEnabled=false;archiveTarget.IsEnabled=false;wadFile.IsEnabled=false;wadSearch.IsEnabled=false;stagedWadTargets.IsEnabled=false;
        status.Text=label+"…";
        try{await execute();status.Text=label+" complete.";}
        catch(WorkbenchCommandException e) when(e.Result is JsonElement result) {status.Text=label+" failed. "+e.Message;PresentResult(result);}
        catch(Exception e){status.Text=label+" failed. "+e.Message;details.Text=e.Message;resultHeadline.Text="Action could not complete.";resultRows.ItemsSource=Array.Empty<string>();rawResult.IsExpanded=true;}
        finally{busy=false;foreach(var b in actions)b.IsEnabled=true;workspace.IsEnabled=true;profiles.IsEnabled=true;profileName.IsEnabled=true;mods.IsEnabled=true;resourceId.IsEnabled=true;archiveTarget.IsEnabled=true;wadFile.IsEnabled=true;wadSearch.IsEnabled=true;stagedWadTargets.IsEnabled=true;}
    }
    void PresentResult(JsonElement result) {
        details.Text=result.ToString();var view=ResultPresentation.From(result);resultHeadline.Text=view.Headline+(view.Rows.Length>500?" First 500 rows shown; full data in technical details.":"");resultRows.ItemsSource=view.Rows.Take(500).ToArray();rawResult.IsExpanded=false;
    }
    async Task BrowseWorkspace() {
        var chosen=await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions{Title="Choose an existing workbench workspace",AllowMultiple=false});
        if(chosen.Count==1&&chosen[0].TryGetLocalPath() is string path) workspace.Text=path;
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
    void ClearWadTargets() {
        stagedWadTargets.ItemsSource=Array.Empty<string>();stagedWadTargets.SelectedItem=null;
        wadTargetWorkspace=wadTargetProfile=wadTargetRevision=null;
    }
    async Task LoadWadTargets()=>await Action("Load staged archive targets",async()=>{
        ClearWadTargets();
        if(CurrentProfile is not string profile)throw new InvalidOperationException("Select a profile.");
        var result=await Client.Run("stage-assets",profile); PresentResult(result);
        var targets=result.GetProperty("entries").EnumerateArray()
            .Where(x=>x.GetProperty("kind").GetString()=="Wad")
            .Select(x=>x.GetProperty("target").GetString()!)
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        if(targets.Length==0)throw new InvalidOperationException("No staged WAD resources. Create and stage an original resource pack.");
        stagedWadTargets.ItemsSource=targets;
        if(targets.Length==1)stagedWadTargets.SelectedItem=targets[0];
        wadTargetWorkspace=workspace.Text;wadTargetProfile=profile;wadTargetRevision=result.GetProperty("revision").GetString();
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
        button.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
        while(busy) await Task.Delay(10);
        if(status.Text?.Contains("failed",StringComparison.OrdinalIgnoreCase)==true)
            throw new IOException(status.Text);
    }

    internal async Task RunHeadlessWorkflow(string path,string package,string? archive) {
        workspace.Text=path;
        await ClickHeadless("Initialize");
        profileName.Text="demo-profile"; await ClickHeadless("Create");
        if(CurrentProfile!="demo-profile") throw new IOException("Profile selection failed.");
        await AddFolderPath("demo-profile",package);
        if(status.Text?.Contains("failed",StringComparison.OrdinalIgnoreCase)==true) throw new IOException(status.Text);
        mods.SelectedIndex=0;
        await ClickHeadless("Enable");
        var row=(mods.ItemsSource as PackageRow[])?.Single();
        if(row?.Enabled!=true) throw new IOException("UI did not refresh enabled package.");
        await ClickHeadless("Stage copy");
        using var staged=JsonDocument.Parse(details.Text??"");
        var rev=staged.RootElement.GetProperty("revision").GetString();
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
        File.WriteAllText(Path.Combine(authoredFolder,"assets","original.txt"),"Original headless test resource.");
        await AddFolderPath("demo-profile",authoredFolder);
        mods.SelectedItem=(mods.ItemsSource as PackageRow[])?.Single(row=>row.Id=="my-resources");
        await ClickHeadless("Enable"); await ClickHeadless("Stage copy"); await ClickHeadless("Export client resources");
        using(var bundle=JsonDocument.Parse(details.Text??""))
            if(bundle.RootElement.GetProperty("resources").GetInt32()!=2||!File.Exists(bundle.RootElement.GetProperty("bundlePath").GetString())) throw new IOException("Client resource export failed.");
        await ClickHeadless("Verify resource export");
        using(var verified=JsonDocument.Parse(details.Text??"")) if(!verified.RootElement.GetProperty("valid").GetBoolean()) throw new IOException("Resource export was not verified.");
        await ClickHeadless("Load staged archive targets");
        if(stagedWadTargets.SelectedItem as string!="GameData/Root.wad")throw new IOException("Staged archive target selection failed.");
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
            await ClickHeadless("Next archive page");
            using(var lastPage=JsonDocument.Parse(details.Text??"")) if(lastPage.RootElement.GetProperty("entries").GetArrayLength()!=1) throw new IOException("Archive last page mismatch.");
            await ClickHeadless("Check staged targets");
            using(var matched=JsonDocument.Parse(details.Text??"")) if(!matched.RootElement.GetProperty("valid").GetBoolean()||matched.RootElement.GetProperty("newEntries").GetInt32()!=2||!resultHeadline.Text!.Contains("2 new names",StringComparison.Ordinal)) throw new IOException("Target matching result mismatch.");
        }
        Console.WriteLine("Workbench desktop buttons, actual bundled CLI, stage plan, disable and rollback passed headlessly.");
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
