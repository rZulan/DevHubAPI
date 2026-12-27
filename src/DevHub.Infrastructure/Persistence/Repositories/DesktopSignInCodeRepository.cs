using DevHub.Application.Abstractions.Persistence;
using DevHub.Domain.Authentication;
using Microsoft.EntityFrameworkCore;

namespace DevHub.Infrastructure.Persistence.Repositories;

internal sealed class DesktopSignInCodeRepository(ApplicationDbContext db) : IDesktopSignInCodeRepository
{
    private DbSet<DesktopSignInCode> Codes => db.Set<DesktopSignInCode>();

    public Task<DesktopSignInCode?> FindAsync(string codeHash, CancellationToken cancellationToken) =>
        Codes.SingleOrDefaultAsync(code => code.CodeHash == codeHash, cancellationToken);

    public async Task DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await Codes.Where(code => code.ExpiresAtUtc <= now).ExecuteDeleteAsync(cancellationToken);

    public void Add(DesktopSignInCode code) => Codes.Add(code);

    public void Remove(DesktopSignInCode code) => Codes.Remove(code);
}
