using DevHub.Domain.Authentication;

namespace DevHub.Application.Abstractions.Persistence;

public interface IDesktopSignInCodeRepository
{
    Task<DesktopSignInCode?> FindAsync(string codeHash, CancellationToken cancellationToken);
    Task DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken);
    void Add(DesktopSignInCode code);
    void Remove(DesktopSignInCode code);
}
