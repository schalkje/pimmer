using System.Net;
using NuGet.Configuration;
using Pimmer.ReleaseCheck;

// Exit codes: 0 no known high or critical vulnerability, 1 vulnerable, 2 the check could not run.
// Same proxy as NuGet itself (nuget.config, http_proxy, then the system's), so that the check works wherever the restore does.
using var http = new HttpClient(new HttpClientHandler
{
    AutomaticDecompression = DecompressionMethods.All,
    Proxy = ProxyCache.Instance.GetProxy(new Uri(ReleaseCheckCommand.DefaultSource)),
    DefaultProxyCredentials = CredentialCache.DefaultCredentials
})
{
    Timeout = TimeSpan.FromSeconds(30)
};
return await ReleaseCheckCommand.RunAsync(args, http, Console.Out);
