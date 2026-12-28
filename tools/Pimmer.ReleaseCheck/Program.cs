using System.Net;
using Pimmer.ReleaseCheck;

// Exit codes: 0 no known high or critical vulnerability, 1 vulnerable, 2 the check could not run.
using var http = new HttpClient(new HttpClientHandler { AutomaticDecompression = DecompressionMethods.All })
{
    Timeout = TimeSpan.FromSeconds(30)
};
return await ReleaseCheckCommand.RunAsync(args, http, Console.Out);
