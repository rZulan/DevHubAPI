using System.ComponentModel.DataAnnotations;
using DevHub.Application.Abstractions.Persistence;
using DevHub.Application.Common;
using MediatR;

namespace DevHub.Application.Users.Commands;

public sealed record SetCurrentUserAvatarCommand(Guid UserId, [property: Required, AvatarImage] string AvatarUrl)
    : IRequest<Result<UserResponse>>;

internal sealed class SetCurrentUserAvatarCommandHandler(IUserRepository users, IUnitOfWork unitOfWork, TimeProvider clock)
    : IRequestHandler<SetCurrentUserAvatarCommand, Result<UserResponse>>
{
    public async Task<Result<UserResponse>> Handle(SetCurrentUserAvatarCommand request, CancellationToken cancellationToken)
    {
        var errors = RequestValidation.Validate(request);
        if (errors.Count > 0)
            return Result<UserResponse>.Failure(new Error("Users.InvalidAvatar", "Choose a valid profile picture.", ErrorType.Validation, errors));

        var user = await users.GetByIdForUpdateAsync(request.UserId, cancellationToken);
        if (user is null)
            return Result<UserResponse>.Failure(new Error("Users.NotFound", "The requested user was not found.", ErrorType.NotFound));

        if (user.AvatarUrl != request.AvatarUrl)
        {
            user.SetProfilePicture(request.AvatarUrl, clock.GetUtcNow());
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return Result<UserResponse>.Success(user.ToUserResponse());
    }
}
