namespace AppLock.Sync.Auth;

/// <summary>
/// Client-side password rules from the spec: at least 10 characters, reject the passwords that
/// appear at the top of every breach list, and give an honest strength hint. Firebase applies its
/// own policy too; this exists to fail fast and to explain the rule before a round trip.
/// </summary>
public static class SyncPasswordPolicy
{
    public const int MinimumLength = 10;

    private static readonly HashSet<string> s_commonPasswords = new(StringComparer.OrdinalIgnoreCase)
    {
        "1234567890", "12345678910", "password", "password1", "password12", "password123",
        "qwerty1234", "qwertyuiop", "iloveyou1", "letmein123", "welcome123", "admin12345",
        "abc1234567", "1q2w3e4r5t", "qazwsxedc1", "password1234", "applock123", "trustno1234",
    };

    public sealed record Result(bool IsAcceptable, string Message, int Strength)
    {
        public static Result Ok(int strength) => new(true, string.Empty, strength);
        public static Result Reject(string message) => new(false, message, 0);
    }

    public static Result Check(string? password)
    {
        if (string.IsNullOrEmpty(password))
        {
            return Result.Reject("Enter a password.");
        }

        if (password.Length < MinimumLength)
        {
            return Result.Reject($"Use at least {MinimumLength} characters.");
        }

        if (s_commonPasswords.Contains(password.Trim()) || IsSingleRepeatedCharacter(password))
        {
            return Result.Reject("That password is too common. Choose something less predictable.");
        }

        return Result.Ok(Strength(password));
    }

    /// <summary>0-4, for a small strength bar: length, mixed case, digits, symbols.</summary>
    public static int Strength(string password)
    {
        if (string.IsNullOrEmpty(password)) return 0;

        int score = 0;
        if (password.Length >= 10) score++;
        if (password.Length >= 16) score++;
        if (password.Any(char.IsLower) && password.Any(char.IsUpper)) score++;
        if (password.Any(char.IsDigit)) score++;
        if (password.Any(c => !char.IsLetterOrDigit(c))) score++;

        return Math.Clamp(score, 0, 4);
    }

    private static bool IsSingleRepeatedCharacter(string password)
        => password.Length > 0 && password.All(c => c == password[0]);
}
