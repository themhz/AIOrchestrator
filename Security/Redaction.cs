using System.Text.RegularExpressions;

// ONE set of rules for credentials, used for everything the app shows or stores (L1 of the v1.0 security audit): the Execution History
// (ExecutionStore.Clean), the live agent activity (ActivityText.Clean), agent memory, the Task Board and the project (plans, results,
// feedback, notes, messages). Conservative on purpose: a harmless value that merely LOOKS secret is replaced too.
public static partial class Redaction
{
    public const string Mark = "[redacted]";

    public static string Redact(string text)
    {
        foreach (var name in new[] { "OPENAI_API_KEY", "CODEX_API_KEY" })   // the actual values of this machine's API-key variables
            if (Environment.GetEnvironmentVariable(name) is { Length: >= 8 } secret) text = text.Replace(secret, Mark);
        foreach (var (pattern, replacement) in Rules) text = pattern.Replace(text, replacement);
        return text;
    }

    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        (PrivateKey(), Mark),
        (Jwt(), Mark),
        (KnownTokens(), Mark),
        (AuthorizationHeader(), "$1authorization: " + Mark),
        (Bearer(), "Bearer " + Mark),
        (OpenAiKey(), Mark),
        (UrlCredentials(), "$1" + Mark + "@"),
        (SecretOption(), "$1$2" + Mark),
        (SecretAssignment(), "$1$2" + Mark),
    ];

    [GeneratedRegex("""-----BEGIN [A-Z ]*PRIVATE KEY-----.*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)""", RegexOptions.Singleline)]
    private static partial Regex PrivateKey();

    [GeneratedRegex("""\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{4,}""")]
    private static partial Regex Jwt();

    [GeneratedRegex("""\b(?:ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{20,}|\bgithub_pat_[A-Za-z0-9_]{20,}|\bglpat-[A-Za-z0-9_-]{20,}|\bxox[abprs]-[A-Za-z0-9-]{10,}|\b(?:AKIA|ASIA)[0-9A-Z]{16}\b|\bAIza[0-9A-Za-z_-]{30,}|\bnpm_[A-Za-z0-9]{36}\b""")]
    private static partial Regex KnownTokens();

    [GeneratedRegex("""(?i)\b(proxy-)?authorization\s*[:=]\s*(?:bearer|basic|token)?\s*\S+""")]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex("""\b[Bb]earer\s+[A-Za-z0-9._~+/=\-]{16,}""")]
    private static partial Regex Bearer();

    [GeneratedRegex("""\bsk-[A-Za-z0-9_\-]{16,}""")]
    private static partial Regex OpenAiKey();

    // user:password@ after a URL scheme. The scheme is not part of the match (a lookbehind checks that one ends there), so it stays as
    // written - the same result as before - and the rule runs in linear time (a leading \w+ was retried from every position of a long word).
    [GeneratedRegex("""(?i)(?<=\w)(://)[^/\s:@]+:[^/\s@]+@""")]
    private static partial Regex UrlCredentials();

    // --token abc, --password=abc, -p...: an option whose name says it is a secret
    [GeneratedRegex("""(?i)(--?(?:token|password|passwd|pwd|secret|api[-_]?key|access[-_]?key|auth[-_]?token|client[-_]?secret|bearer))([=\s]+)\S+""")]
    private static partial Regex SecretOption();

    // MY_API_KEY=abc123, "password": "hunter22", aws_secret_access_key: ...: a name that ENDS in a secret word, followed by a value of 4+ characters
    // (so max_tokens: 100 or token_count = 3 are left alone)
    // The match starts at the secret word: the rest of the name before it (MY_, aws_) stays as written - the same result as before - and the
    // rule runs in linear time (a leading \b[\w.-]* rescanned the rest of the text from every word boundary).
    [GeneratedRegex("""(?i)((?:token|secret|passw(?:or)?d|pwd|api[_-]?key|access[_-]?key|secret[_-]?key|app[_-]?key|credentials?|private[_-]?key)"?)(\s*[=:]\s*)(?:"[^"]{4,}"|'[^']{4,}'|[^\s"',;]{4,})""")]
    private static partial Regex SecretAssignment();
}
