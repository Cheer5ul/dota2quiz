using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Web;

namespace DotaQuizBot.Web;

public record TelegramUser(long Id, string? FirstName);

// Checks Telegram.WebApp.initData: proves the request really comes from our bot's Mini App
// and tells us who the player is. https://core.telegram.org/bots/webapps#validating-data-received-via-the-mini-app
public static class InitData
{
    public static TelegramUser? Validate(string? initData, string? botToken, TimeSpan maxAge)
    {
        if (string.IsNullOrEmpty(initData) || string.IsNullOrEmpty(botToken)) return null;

        var fields = HttpUtility.ParseQueryString(initData);
        var hash = fields["hash"];
        if (hash is null) return null;

        var dataCheck = string.Join("\n", fields.AllKeys
            .Where(k => k is not null && k != "hash")
            .OrderBy(k => k, StringComparer.Ordinal)
            .Select(k => $"{k}={fields[k]}"));

        var secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(botToken));
        var expected = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(dataCheck));
        byte[] given;
        try { given = Convert.FromHexString(hash); }
        catch (FormatException) { return null; }
        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return null;

        if (!long.TryParse(fields["auth_date"], out var authDate)
            || DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(authDate) > maxAge) return null;

        if (fields["user"] is not { } userJson) return null;
        using var doc = JsonDocument.Parse(userJson);
        var root = doc.RootElement;
        return new TelegramUser(root.GetProperty("id").GetInt64(),
            root.TryGetProperty("first_name", out var fn) ? fn.GetString() : null);
    }

    // Self-check: sign fake data the way Telegram does and make sure Validate accepts it and rejects tampering.
    public static bool SelfTest()
    {
        const string token = "123456:TEST";
        var auth = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var user = "{\"id\":42,\"first_name\":\"Тест\"}";
        var pairs = new SortedDictionary<string, string>(StringComparer.Ordinal) { ["auth_date"] = auth.ToString(), ["query_id"] = "q1", ["user"] = user };
        var secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(token));
        var hash = Convert.ToHexStringLower(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(string.Join("\n", pairs.Select(p => $"{p.Key}={p.Value}")))));
        var query = string.Join("&", pairs.Select(p => $"{p.Key}={Uri.EscapeDataString(p.Value)}")) + $"&hash={hash}";

        var ok = Validate(query, token, TimeSpan.FromDays(1)) is { Id: 42, FirstName: "Тест" };
        var tampered = Validate(query.Replace("%2C", "%2C%20"), token, TimeSpan.FromDays(1)) is null;
        var wrongToken = Validate(query, "999:OTHER", TimeSpan.FromDays(1)) is null;
        return ok && tampered && wrongToken;
    }
}
