using PolyPane.Core.Models;

namespace PolyPane.Core.Services;

public interface ISettingsService
{
    string SettingsDirectory { get; }
    Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default);
}
