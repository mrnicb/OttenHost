using OttenHost.Core.Models;

namespace OttenHost.Services.RemoteAdmin;

public interface IRemoteAdminClient
{
    Task<string> SendCommandAsync(ServerProfile profile, string command, CancellationToken cancellationToken = default);
}
