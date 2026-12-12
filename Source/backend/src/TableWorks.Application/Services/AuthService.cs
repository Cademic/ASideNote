using System.Security.Cryptography;
using System.Text;
using Google.Apis.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using ASideNote.Application.DTOs.Auth;
using ASideNote.Application.Common.Exceptions;
using ASideNote.Application.DTOs.Users;
using ASideNote.Application.Interfaces;
using ASideNote.Core.Entities;
using ASideNote.Core.Interfaces;

namespace ASideNote.Application.Services;

public sealed class AuthService : IAuthService
{
    /// <summary>Default avatar keys for new users. Must match UserService.AllowedProfilePictureKeys and frontend.</summary>
    private static readonly string[] DefaultAvatarKeys = { "avatar-1", "avatar-2", "avatar-3", "avatar-4", "avatar-5", "avatar-6", "avatar-7", "avatar-8" };

    private static string GetRandomDefaultAvatarKey() =>
        DefaultAvatarKeys[RandomNumberGenerator.GetInt32(DefaultAvatarKeys.Length)];

    private static long GetStorageLimitBytesFromEnv()
    {
        var mb = Environment.GetEnvironmentVariable("USER_STORAGE_LIMIT_MB");
        if (string.IsNullOrWhiteSpace(mb) || !long.TryParse(mb, out var limitMb) || limitMb <= 0)
            return 524_288_000;
        return limitMb * 1024L * 1024L;
    }

    private readonly IRepository<User> _userRepo;
    private readonly IRepository<RefreshToken> _refreshTokenRepo;
    private readonly IRepository<EmailVerificationToken> _verificationTokenRepo;
    private readonly IRepository<ExternalLogin> _externalLoginRepo;
    private readonly IUnitOfWork _unitOfWork;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ITokenService _tokenService;
    private readonly IEmailVerificationSender _verificationSender;
    private readonly IDbExceptionClassifier _dbExceptions;
    private readonly IRefreshTokenStore _refreshTokenStore;
    private readonly ILogger<AuthService> _logger;
    private readonly IUserService _userService;
    private readonly IEmailVerificationStatusService _emailVerificationStatus;
    private readonly IEmailVerificationTokenStore _verificationTokenStore;

    private static readonly string? GoogleClientId =
        Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID");

    public AuthService(
        IRepository<User> userRepo,
        IRepository<RefreshToken> refreshTokenRepo,
        IRepository<EmailVerificationToken> verificationTokenRepo,
        IRepository<ExternalLogin> externalLoginRepo,
        IUnitOfWork unitOfWork,
        IPasswordHasher passwordHasher,
        ITokenService tokenService,
        IEmailVerificationSender verificationSender,
        IDbExceptionClassifier dbExceptions,
        IRefreshTokenStore refreshTokenStore,
        ILogger<AuthService> logger,
        IUserService userService,
        IEmailVerificationStatusService emailVerificationStatus,
        IEmailVerificationTokenStore verificationTokenStore)
    {
        _userRepo = userRepo;
        _refreshTokenRepo = refreshTokenRepo;
        _verificationTokenRepo = verificationTokenRepo;
        _externalLoginRepo = externalLoginRepo;
        _unitOfWork = unitOfWork;
        _passwordHasher = passwordHasher;
        _tokenService = tokenService;
        _verificationSender = verificationSender;
        _dbExceptions = dbExceptions;
        _refreshTokenStore = refreshTokenStore;
        _logger = logger;
        _userService = userService;
        _emailVerificationStatus = emailVerificationStatus;
        _verificationTokenStore = verificationTokenStore;
    }

    // -----------------------------------------------------------------------
    // Register (email/password) — creates unverified account, sends email
    // -----------------------------------------------------------------------
    /// <summary>Same body for a new account and for an email that's already registered (no enumeration).</summary>
    public const string RegisterAcceptedMessage =
        "Check your email to verify your account, then sign in.";

    public async Task<RegisterResponse> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        // Usernames are public (profiles, search), so a taken username can still be a 409.
        // Email/Username are citext (case-insensitive) with unique indexes over all rows, so
        // soft-deleted accounts are included here to keep their email/username reserved.
        var normalizedUsername = request.Username.Trim();
        var existingUsername = await _userRepo.Query()
            .IgnoreQueryFilters()
            .AnyAsync(u => u.Username == normalizedUsername, cancellationToken);
        if (existingUsername)
            throw new ConflictException("A user with this username already exists.");

        // Emails are private: an already-registered email gets the same 202 and message as a new
        // account, after the same password-hashing work, and nothing is created or sent.
        var existingEmail = await _userRepo.Query()
            .IgnoreQueryFilters()
            .AnyAsync(u => u.Email == request.Email, cancellationToken);
        if (existingEmail)
        {
            _ = _passwordHasher.HashPassword(request.Password);
            await EqualizeTimingAsync(cancellationToken);
            return new RegisterResponse { Message = RegisterAcceptedMessage };
        }

        var user = new User
        {
            Username = request.Username,
            StorageLimitBytes = GetStorageLimitBytesFromEnv(),
            Email = request.Email,
            PasswordHash = _passwordHasher.HashPassword(request.Password),
            Role = "User",
            CreatedAt = DateTime.UtcNow,
            IsActive = true,
            IsEmailVerified = false,
            ProfilePictureKey = GetRandomDefaultAvatarKey()
        };

        await _userRepo.AddAsync(user, cancellationToken);
        try
        {
            await _unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (_dbExceptions.IsUniqueViolation(ex))
        {
            // Lost a race with a concurrent registration (unique index on citext Email/Username).
            if (_dbExceptions.IsUniqueViolation(ex, "Username"))
                throw new ConflictException("A user with this username already exists.", ex);
            return new RegisterResponse { Message = RegisterAcceptedMessage };
        }

        // Send verification email. No session is issued here: the user signs in after registering,
        // so the response can't tell a new account apart from an existing email.
        await _verificationSender.SendVerificationAsync(user, cancellationToken);

        return new RegisterResponse { Message = RegisterAcceptedMessage };
    }

    // Lazily computed hash of a random value, verified against when the account doesn't exist or has
    // no password, so a login for an unknown email costs the same as a wrong password.
    private string? _dummyPasswordHash;
    private string DummyPasswordHash => _dummyPasswordHash ??= _passwordHasher.HashPassword(Guid.NewGuid().ToString("N"));

    /// <summary>
    /// Pads the paths that skip sending an email (existing email on register, unknown or throttled email
    /// on resend) by roughly the time a send takes, so response timing doesn't reveal which path ran.
    /// </summary>
    private static Task EqualizeTimingAsync(CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(150, 350)), cancellationToken);

    // -----------------------------------------------------------------------
    // Login (email/password)
    // -----------------------------------------------------------------------
    public async Task<AuthResponse> LoginAsync(LoginRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _userRepo.Query()
            .FirstOrDefaultAsync(u => u.Email == request.Email, cancellationToken);

        // Always run one password verification so unknown emails take as long as wrong passwords.
        var hasPassword = user is not null && !string.IsNullOrEmpty(user.PasswordHash);
        var passwordOk = _passwordHasher.VerifyPassword(request.Password, hasPassword ? user!.PasswordHash! : DummyPasswordHash);
        if (!hasPassword || !passwordOk)
            throw new UnauthorizedAccessException("Invalid email or password.");

        // hasPassword is only true when user is non-null.
        if (!user!.IsActive)
            throw new UnauthorizedAccessException("Account is deactivated.");

        user.LastLoginAt = DateTime.UtcNow;
        _userRepo.Update(user);

        var accessToken = _tokenService.GenerateAccessToken(user);
        var rawRefreshToken = await StartRefreshTokenFamilyAsync(user.Id, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return new AuthResponse
        {
            UserId = user.Id,
            Username = user.Username,
            Email = user.Email,
            IsEmailVerified = user.IsEmailVerified,
            ProfilePictureKey = user.ProfilePictureKey,
            Token = accessToken,
            RefreshToken = rawRefreshToken,
            ExpiresIn = _tokenService.AccessTokenExpirationMinutes * 60
        };
    }

    // -----------------------------------------------------------------------
    // Refresh
    // -----------------------------------------------------------------------
    public async Task<TokenResponse> RefreshAsync(RefreshRequest request, CancellationToken cancellationToken = default)
    {
        var tokenHash = _tokenService.HashRefreshToken(request.RefreshToken);

        var storedToken = await _refreshTokenRepo.Query()
            .AsNoTracking()
            .Include(rt => rt.User)
            .FirstOrDefaultAsync(rt => rt.TokenHash == tokenHash, cancellationToken);

        if (storedToken is null)
            throw new UnauthorizedAccessException("Invalid or expired refresh token.");

        // Reuse detection: a token that was already rotated or revoked is being presented again,
        // so it may have been stolen. Kill the whole family (every session descended from that login).
        if (storedToken.RevokedAt is not null || storedToken.ReplacedByTokenId is not null)
        {
            await RevokeFamilyAsync(storedToken.UserId, storedToken.FamilyId, RevokedReasonReuseDetected, cancellationToken);
            _logger.LogWarning("Refresh token reuse detected for user {UserId} (family {FamilyId}); family revoked",
                storedToken.UserId, storedToken.FamilyId);
            throw new UnauthorizedAccessException("Invalid or expired refresh token.");
        }

        if (storedToken.ExpiresAt < DateTime.UtcNow)
            throw new UnauthorizedAccessException("Invalid or expired refresh token.");

        if (storedToken.User is null || !storedToken.User.IsActive)
            throw new UnauthorizedAccessException("Account is deactivated.");

        var newRawRefreshToken = _tokenService.GenerateRefreshToken();
        var newTokenHash = _tokenService.HashRefreshToken(newRawRefreshToken);
        var newTokenId = Guid.NewGuid();

        var rotated = await _unitOfWork.ExecuteInTransactionAsync(async ct =>
        {
            var now = DateTime.UtcNow;

            // Atomic claim: only one concurrent request can revoke this still-active token
            // (UPDATE ... WHERE Id = @id AND RevokedAt IS NULL; must affect exactly 1 row).
            var claimed = await _refreshTokenStore.TryRevokeForRotationAsync(storedToken.Id, newTokenHash, now, ct);

            if (!claimed)
            {
                // Someone else rotated it first: treat as reuse.
                await RevokeFamilyAsync(storedToken.UserId, storedToken.FamilyId, RevokedReasonReuseDetected, ct);
                return false;
            }

            await _refreshTokenRepo.AddAsync(new RefreshToken
            {
                Id = newTokenId,
                UserId = storedToken.UserId,
                // Legacy tokens (FamilyId == Guid.Empty) start a fresh family instead of copying Guid.Empty.
                FamilyId = storedToken.FamilyId == Guid.Empty ? newTokenId : storedToken.FamilyId,
                TokenHash = newTokenHash,
                ExpiresAt = now.AddDays(7),
                CreatedAt = now
            }, ct);
            await _unitOfWork.SaveChangesAsync(ct);

            await _refreshTokenStore.SetReplacedByAsync(storedToken.Id, newTokenId, ct);

            return true;
        }, cancellationToken);

        if (!rotated)
        {
            _logger.LogWarning("Concurrent refresh token reuse for user {UserId} (family {FamilyId}); family revoked",
                storedToken.UserId, storedToken.FamilyId);
            throw new UnauthorizedAccessException("Invalid or expired refresh token.");
        }

        return new TokenResponse
        {
            Token = _tokenService.GenerateAccessToken(storedToken.User),
            RefreshToken = newRawRefreshToken,
            ExpiresIn = _tokenService.AccessTokenExpirationMinutes * 60
        };
    }

    // -----------------------------------------------------------------------
    // Logout
    // -----------------------------------------------------------------------
    public async Task LogoutAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var activeTokens = await _refreshTokenRepo.Query()
            .Where(rt => rt.UserId == userId && rt.RevokedAt == null)
            .ToListAsync(cancellationToken);

        foreach (var token in activeTokens)
        {
            token.RevokedAt = DateTime.UtcNow;
            token.RevokedReason = RevokedReasonLogout;
            _refreshTokenRepo.Update(token);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);

        try
        {
            await _userService.RecordPresenceAsync(userId, new UpdatePresenceRequest { Leave = true }, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clear presence on logout for user {UserId}", userId);
        }
    }

    // -----------------------------------------------------------------------
    // Email verification
    // -----------------------------------------------------------------------
    public async Task VerifyEmailAsync(string token, CancellationToken cancellationToken = default)
    {
        var tokenHash = EmailVerificationSender.HashToken(token);

        var verificationToken = await _verificationTokenRepo.Query()
            .Include(vt => vt.User)
            .FirstOrDefaultAsync(vt => vt.TokenHash == tokenHash, cancellationToken);

        if (verificationToken is null)
            throw new BadRequestException("Invalid verification token.", "InvalidVerificationToken");

        if (verificationToken.ConsumedAt is not null)
            throw new BadRequestException("This verification link has already been used.", "VerificationTokenUsed");

        if (verificationToken.ExpiresAt < DateTime.UtcNow)
            throw new BadRequestException("This verification link has expired. Please request a new one.", "VerificationTokenExpired");

        var now = DateTime.UtcNow;

        // The token is bound to the address it was sent to. If the user's email changed since (or the user is
        // gone), burn the token and answer exactly like an unknown token.
        if (verificationToken.User is null
            || !string.Equals(verificationToken.Email, verificationToken.User.Email, StringComparison.OrdinalIgnoreCase))
        {
            await _verificationTokenStore.TryConsumeAsync(verificationToken.Id, now, cancellationToken);
            _logger.LogWarning("Verification token {TokenId} rejected: issued for a different email than the user's current one", verificationToken.Id);
            throw new BadRequestException("Invalid verification token.", "InvalidVerificationToken");
        }

        // Single conditional UPDATE ... WHERE ConsumedAt IS NULL: only one concurrent request can win.
        if (!await _verificationTokenStore.TryConsumeAsync(verificationToken.Id, now, cancellationToken))
            throw new BadRequestException("This verification link has already been used.", "VerificationTokenUsed");

        // Verify the user
        if (verificationToken.User is not null && !verificationToken.User.IsEmailVerified)
        {
            verificationToken.User.IsEmailVerified = true;
            verificationToken.User.EmailVerifiedAt = now;
            _userRepo.Update(verificationToken.User);
        }

        await _unitOfWork.SaveChangesAsync(cancellationToken);
        _emailVerificationStatus.Invalidate(verificationToken.UserId);
        _logger.LogInformation("Email verified for user {UserId}", verificationToken.UserId);
    }

    public async Task ResendVerificationAsync(string email, CancellationToken cancellationToken = default)
    {
        var user = await _userRepo.Query()
            .FirstOrDefaultAsync(u => u.Email == email, cancellationToken);

        // Silent success to prevent email enumeration (same response and similar timing for every case).
        if (user is null || user.IsEmailVerified)
        {
            await EqualizeTimingAsync(cancellationToken);
            return;
        }

        // Throttle: check if a token was sent in the last 2 minutes
        var recentToken = await _verificationTokenRepo.Query()
            .Where(vt => vt.UserId == user.Id && vt.ConsumedAt == null)
            .OrderByDescending(vt => vt.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        // Throttled: succeed silently too. A distinct error here would confirm the email has an unverified account.
        if (recentToken is not null && recentToken.CreatedAt > DateTime.UtcNow.AddMinutes(-2))
        {
            await EqualizeTimingAsync(cancellationToken);
            return;
        }

        await _verificationSender.SendVerificationAsync(user, cancellationToken);
    }

    // -----------------------------------------------------------------------
    // Google login/signup
    // -----------------------------------------------------------------------
    public async Task<AuthResponse> GoogleLoginAsync(string idToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(GoogleClientId))
            throw new ConflictException("Google login is not configured.");

        GoogleJsonWebSignature.Payload payload;
        try
        {
            var settings = new GoogleJsonWebSignature.ValidationSettings
            {
                Audience = new[] { GoogleClientId }
            };
            payload = await GoogleJsonWebSignature.ValidateAsync(idToken, settings);
        }
        catch (InvalidJwtException)
        {
            throw new UnauthorizedAccessException("Invalid Google token.");
        }

        if (!payload.EmailVerified)
            throw new UnauthorizedAccessException("Google account email is not verified.");

        var googleUserId = payload.Subject;
        var googleEmail = payload.Email;
        var googleName = payload.Name ?? payload.Email.Split('@')[0];

        // Check if we already have this Google account linked
        var existingLogin = await _externalLoginRepo.Query()
            .Include(el => el.User)
            .FirstOrDefaultAsync(el => el.Provider == "Google" && el.ProviderUserId == googleUserId, cancellationToken);

        User user;

        if (existingLogin?.User is not null)
        {
            // Returning Google user
            user = existingLogin.User;
        }
        else
        {
            // Check if a local account with this email exists (compare case-insensitively so a
            // case-variant account can never be silently linked or duplicated).
            // Email is citext, so this equality is case-insensitive.
            var trimmedGoogleEmail = googleEmail.Trim();
            var matchingUsers = await _userRepo.Query()
                .Where(u => u.Email == trimmedGoogleEmail)
                .Take(2)
                .ToListAsync(cancellationToken);

            if (matchingUsers.Count > 0)
            {
                // Linking rule: Google (email_verified = true, checked above) is linked to an existing
                // local account ONLY when exactly one account matches, its stored email is exactly the
                // Google email, and that account has already verified its email itself. Otherwise we
                // refuse: an unverified local account may have been pre-registered by someone else, and
                // linking it would hand that person's account (and password) access to this identity.
                var existingUser = matchingUsers.Count == 1
                    && string.Equals(matchingUsers[0].Email, googleEmail, StringComparison.Ordinal)
                    ? matchingUsers[0]
                    : null;

                if (existingUser is null || !existingUser.IsEmailVerified)
                {
                    _logger.LogWarning(
                        "Google login refused: local account(s) for this email exist but are unverified or ambiguous (Google sub {GoogleSub})",
                        googleUserId);
                    throw new ConflictException(
                        "An account with this email already exists but can't be linked to Google yet. Sign in with your email and password and verify your email first.");
                }

                // Link Google to the existing, already-verified account
                user = existingUser;

                var externalLogin = new ExternalLogin
                {
                    UserId = user.Id,
                    Provider = "Google",
                    ProviderUserId = googleUserId,
                    ProviderEmail = googleEmail,
                    CreatedAt = DateTime.UtcNow
                };
                await _externalLoginRepo.AddAsync(externalLogin, cancellationToken);
            }
            else
            {
                // Create new user from Google
                user = new User
                {
                    Username = await GenerateUniqueUsername(googleName, cancellationToken),
                    Email = googleEmail,
                    StorageLimitBytes = GetStorageLimitBytesFromEnv(),
                    PasswordHash = string.Empty, // No password for Google-only accounts
                    Role = "User",
                    CreatedAt = DateTime.UtcNow,
                    IsActive = true,
                    IsEmailVerified = true, // Google emails are verified
                    EmailVerifiedAt = DateTime.UtcNow,
                    ProfilePictureKey = GetRandomDefaultAvatarKey()
                };

                await _userRepo.AddAsync(user, cancellationToken);
                try
                {
                    await _unitOfWork.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex) when (_dbExceptions.IsUniqueViolation(ex))
                {
                    // e.g. a soft-deleted account still holds this email (reserved by the unique index).
                    _logger.LogWarning("Google sign-up refused: unique violation creating user (Google sub {GoogleSub})", googleUserId);
                    throw new ConflictException(
                        "An account with this email already exists and can't be used for Google sign-in.", ex);
                }

                var externalLogin = new ExternalLogin
                {
                    UserId = user.Id,
                    Provider = "Google",
                    ProviderUserId = googleUserId,
                    ProviderEmail = googleEmail,
                    CreatedAt = DateTime.UtcNow
                };
                await _externalLoginRepo.AddAsync(externalLogin, cancellationToken);
            }
        }

        if (!user.IsActive)
            throw new UnauthorizedAccessException("Account is deactivated.");

        user.LastLoginAt = DateTime.UtcNow;
        _userRepo.Update(user);

        var accessToken = _tokenService.GenerateAccessToken(user);
        var rawRefreshToken = await StartRefreshTokenFamilyAsync(user.Id, cancellationToken);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Google login for user {UserId} ({Email})", user.Id, user.Email);

        return new AuthResponse
        {
            UserId = user.Id,
            Username = user.Username,
            Email = user.Email,
            IsEmailVerified = user.IsEmailVerified,
            ProfilePictureKey = user.ProfilePictureKey,
            Token = accessToken,
            RefreshToken = rawRefreshToken,
            ExpiresIn = _tokenService.AccessTokenExpirationMinutes * 60
        };
    }

    // -----------------------------------------------------------------------
    // Helpers
    // -----------------------------------------------------------------------
    private const string RevokedReasonLogout = "logout";
    private const string RevokedReasonReuseDetected = "reuse_detected";

    /// <summary>Adds (unsaved) the first refresh token of a new rotation family; FamilyId = the token's own Id. Returns the raw token.</summary>
    private async Task<string> StartRefreshTokenFamilyAsync(Guid userId, CancellationToken cancellationToken)
    {
        var rawRefreshToken = _tokenService.GenerateRefreshToken();
        var tokenId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await _refreshTokenRepo.AddAsync(new RefreshToken
        {
            Id = tokenId,
            FamilyId = tokenId,
            UserId = userId,
            TokenHash = _tokenService.HashRefreshToken(rawRefreshToken),
            ExpiresAt = now.AddDays(7),
            CreatedAt = now
        }, cancellationToken);

        return rawRefreshToken;
    }

    /// <summary>
    /// Revokes every still-active token in the user's family (committed immediately). Always scoped to the user,
    /// so legacy tokens (FamilyId == Guid.Empty) can never revoke another user's tokens. For legacy tokens, the
    /// user's legacy tokens and everything rotated from them are revoked.
    /// </summary>
    private Task RevokeFamilyAsync(Guid userId, Guid familyId, string reason, CancellationToken cancellationToken) =>
        familyId == Guid.Empty
            ? _refreshTokenStore.RevokeLegacyTokensAsync(userId, reason, DateTime.UtcNow, cancellationToken)
            : _refreshTokenStore.RevokeFamilyAsync(userId, familyId, reason, DateTime.UtcNow, cancellationToken);

    private async Task<string> GenerateUniqueUsername(string baseName, CancellationToken cancellationToken)
    {
        // Sanitize to alphanumeric + underscores
        var sanitized = new string(baseName.Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(sanitized) || sanitized.Length < 3)
            sanitized = "user";

        var candidate = sanitized;
        var attempt = 0;

        // citext: case-insensitive; includes soft-deleted users, whose usernames stay reserved.
        while (await _userRepo.Query().IgnoreQueryFilters().AnyAsync(u => u.Username == candidate, cancellationToken))
        {
            attempt++;
            candidate = $"{sanitized}{RandomNumberGenerator.GetInt32(1000, 9999)}";
            if (attempt > 10) candidate = $"user_{Guid.NewGuid():N}"[..16];
        }

        return candidate;
    }
}
