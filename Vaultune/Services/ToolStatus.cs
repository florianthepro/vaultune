using System.Diagnostics;

namespace Jellyfin.Plugin.Vaultune.Services;

public sealed record ToolAvailability(string Name,bool Available,string Message);

public sealed class ToolStatus
{
    public async Task<IReadOnlyList<ToolAvailability>> CheckAsync(CancellationToken token)
    {
        var tools=new[]{"yt-dlp","ffmpeg","ffprobe"};
        var result=new List<ToolAvailability>();
        foreach(var tool in tools)
        {
            var start=new ProcessStartInfo(tool){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true,CreateNoWindow=true};
            start.ArgumentList.Add((tool is "ffmpeg" or "ffprobe")?"-version":"--version");
            using var process=new Process{StartInfo=start};
            var started=false;
            try
            {
                if(!process.Start()){result.Add(new(tool,false,"Could not start tool"));continue;}
                started=true;
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(8));
                var output=process.StandardOutput.ReadToEndAsync(timeout.Token);
                var error=process.StandardError.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                _=await output.ConfigureAwait(false);
                _=await error.ConfigureAwait(false);
                result.Add(new(tool,process.ExitCode==0,process.ExitCode==0?"Available":"Version check failed"));
            }
            catch(System.ComponentModel.Win32Exception){result.Add(new(tool,false,"Not installed or not on PATH"));}
            catch(OperationCanceledException) when(!token.IsCancellationRequested){result.Add(new(tool,false,"Version check timed out"));}
            finally {if(started&&!process.HasExited)process.Kill(entireProcessTree:true);}
        }
        return result;
    }
}
