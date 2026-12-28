// SPDX-License-Identifier: AGPL-3.0-only
using System.Diagnostics;
using System.Text.Json;

namespace SpiralLoader.Workbench.Desktop;

internal sealed class WorkbenchCommandException(string message,JsonElement? result):IOException(message) { public JsonElement? Result { get; }=result; }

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
        if(process.ExitCode!=0) {
            JsonElement? result=null;
            try {using var failure=JsonDocument.Parse(output);result=failure.RootElement.Clone();} catch(JsonException) { }
            string error=(await stderr).Trim();
            throw new WorkbenchCommandException(error.Length>0?error:"The operation reported a validation failure.",result);
        }
        using var document=JsonDocument.Parse(output);
        return document.RootElement.Clone();
    }
}
