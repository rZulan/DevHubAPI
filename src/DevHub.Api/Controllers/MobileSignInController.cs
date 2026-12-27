using System.Text.Json;
using DevHub.Api.Security;
using DevHub.Application.Authentication;
using DevHub.Application.Authentication.ExternalAuthentication;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace DevHub.Api.Controllers;

[Tags("Authentication")]
[Route("api/auth/mobile")]
[AllowAnonymous]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public sealed class MobileSignInController(ISender sender, MobileGoogleSignIn google, MobileGitHubSignIn github) : ApiControllerBase
{
    [HttpGet("google")]
    public IActionResult GoogleConfiguration() => google.IsConfigured
        ? Ok(new { google.IosClientId, google.WebClientId })
        : NotFound();

    [HttpPost("google")]
    [EnableRateLimiting("auth-login")]
    [RequestSizeLimit(12_288)]
    public async Task<IActionResult> SignInWithGoogle(GoogleRequest request, CancellationToken cancellationToken)
    {
        if (!google.IsConfigured)
            return NotFound();
        if (!DesktopSignInService.IsChallengeValid(request.Challenge) || request.IdToken is not { Length: > 0 and <= 8192 } idToken)
            return BadRequest();

        System.Security.Claims.ClaimsPrincipal? principal;
        try
        {
            principal = await google.ValidateAsync(idToken, cancellationToken);
        }
        catch (InvalidOperationException)
        {
            return StatusCode(503);
        }

        var identity = principal is null ? null : AuthController.CreateExternalIdentity("google", principal);
        if (identity is null)
            return Unauthorized();

        var grant = await sender.Send(new AuthorizeMobileSignInCommand(identity, request.Challenge!), cancellationToken);
        return grant.IsSuccess ? Ok(new { code = grant.Value }) : Conflict(new { error = grant.Error!.Code });
    }

    [HttpPost("github/start")]
    [EnableRateLimiting("auth-login")]
    [RequestSizeLimit(1024)]
    public async Task<IActionResult> StartGitHub(GitHubStartRequest request, CancellationToken cancellationToken)
    {
        if (!DesktopSignInService.IsChallengeValid(request.Challenge))
            return BadRequest();

        try
        {
            var attempt = await github.StartAsync(request.Challenge!, cancellationToken);
            return attempt is null ? NotFound() : Ok(attempt);
        }
        catch (Exception error) when (IsProviderFailure(error, cancellationToken))
        {
            return StatusCode(503);
        }
    }

    [HttpPost("github/poll")]
    [RequestSizeLimit(1024)]
    public async Task<IActionResult> PollGitHub(GitHubPollRequest request, CancellationToken cancellationToken)
    {
        if (request.Key is not { Length: 64 } key || !key.All(char.IsAsciiHexDigitUpper))
            return BadRequest();

        try
        {
            var attempt = await github.PollAsync(key, async (principal, challenge) =>
            {
                var identity = AuthController.CreateExternalIdentity("github", principal);
                if (identity is null)
                    return new("unverified-email");

                var grant = await sender.Send(new AuthorizeMobileSignInCommand(identity, challenge), cancellationToken);
                return grant.IsSuccess ? new("approved", grant.Value) : new("link-account");
            }, cancellationToken);
            return Ok(attempt);
        }
        catch (Exception error) when (IsProviderFailure(error, cancellationToken))
        {
            return StatusCode(503);
        }
    }

    private static bool IsProviderFailure(Exception error, CancellationToken cancellationToken) =>
        error is HttpRequestException or JsonException || error is OperationCanceledException && !cancellationToken.IsCancellationRequested;

    public sealed record GoogleRequest(string? Challenge, string? IdToken);
    public sealed record GitHubStartRequest(string? Challenge);
    public sealed record GitHubPollRequest(string? Key);
}
