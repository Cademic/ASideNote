using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ASideNote.Application.Interfaces;
using ASideNote.Core.Entities;
using ASideNote.Core.Interfaces;

namespace ASideNote.Application.Services;

public sealed class EmailVerificationSender : IEmailVerificationSender
{
    private static readonly string FrontendUrl =
        Environment.GetEnvironmentVariable("FRONTEND_URL") ?? "http://localhost:5173";

    private readonly IRepository<EmailVerificationToken> _verificationTokenRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IEmailService _emailService;
    private readonly ILogger<EmailVerificationSender> _logger;

    public EmailVerificationSender(
        IRepository<EmailVerificationToken> verificationTokenRepo,
        IUnitOfWork unitOfWork,
        IEmailService emailService,
        ILogger<EmailVerificationSender> logger)
    {
        _verificationTokenRepo = verificationTokenRepo;
        _unitOfWork = unitOfWork;
        _emailService = emailService;
        _logger = logger;
    }

    public async Task SendVerificationAsync(User user, CancellationToken cancellationToken = default)
    {
        var rawToken = GenerateRandomToken();

        var entity = new EmailVerificationToken
        {
            UserId = user.Id,
            TokenHash = HashToken(rawToken),
            // Bound to the address it was sent to; VerifyEmailAsync rejects it if the user's email has changed.
            Email = user.Email,
            ExpiresAt = DateTime.UtcNow.AddHours(24),
            CreatedAt = DateTime.UtcNow
        };

        await _verificationTokenRepo.AddAsync(entity, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        var verificationUrl = $"{FrontendUrl}/verify-email?token={Uri.EscapeDataString(rawToken)}";

        try
        {
            await _emailService.SendVerificationEmailAsync(user.Email, user.Username, verificationUrl, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send verification email for user {UserId}", user.Id);
            // Don't fail the calling flow (registration / email change) if email sending fails
        }
    }

    public async Task InvalidateOutstandingTokensAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var outstanding = await _verificationTokenRepo.Query()
            .Where(vt => vt.UserId == userId && vt.ConsumedAt == null)
            .ToListAsync(cancellationToken);

        var now = DateTime.UtcNow;
        foreach (var token in outstanding)
        {
            token.ConsumedAt = now;
            _verificationTokenRepo.Update(token);
        }
    }

    /// <summary>SHA-256 + base64; must match AuthService.VerifyEmailAsync's lookup.</summary>
    internal static string HashToken(string token)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToBase64String(hash);
    }

    private static string GenerateRandomToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(32);
        return Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").TrimEnd('=');
    }
}
