using MediatR;
using DevHub.Application.Common;

namespace DevHub.Application.Authentication.ExternalAuthentication;

public sealed record ExternalSignInCommand(ExternalIdentity Identity)
    : IRequest<Result<AuthenticationResponse>>;

public sealed record AuthorizeMobileSignInCommand(ExternalIdentity Identity, string Challenge)
    : IRequest<Result<string>>;
