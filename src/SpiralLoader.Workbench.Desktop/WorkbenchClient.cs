// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using System.Text.Json;

namespace SpiralLoader.Workbench.Desktop;

internal sealed class WorkbenchClient(string workspace)
{
    public async Task<JsonElement> Run(params string[] arguments)
    {
        var cli=Path.Combine(AppContext.BaseDirectory,"workbench","SpiralLoader.Workbench.dll");
        if(!File.Exists(cli)) throw new IOException("The bundled workbench executable is missing. Rebuild the desktop project.");
        var psi=new ProcessStartInfo("dotnet") {
            UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true,
            WorkingDirectory=AppContext.BaseDirectory
        };
        psi.ArgumentList.Add(cli);
        psi.ArgumentList.Add(Path.GetFullPath(workspace));
        foreach(var argument in arguments) psi.ArgumentList.Add(argument);
        using var process=Process.Start(psi)??throw new IOException("Could not start the bundled workbench.");
        var stdout=process.StandardOutput.ReadToEndAsync();
        var stderr=process.StandardError.ReadToEndAsync();
        using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch(OperationCanceledException) {
            if(!process.HasExited) process.Kill(entireProcessTree:false);
            throw new IOException("Workbench action exceeded its time limit. Check the local profile before retrying.");
        }
        var output=await stdout;
        if(process.ExitCode!=0) throw new IOException((await stderr).Trim()+"\n"+output.Trim());
        using var document=JsonDocument.Parse(output);
        return document.RootElement.Clone();
    }
}
