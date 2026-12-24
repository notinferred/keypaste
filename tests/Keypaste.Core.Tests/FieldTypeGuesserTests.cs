using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>The type a field is guessed to have from its name, its value's shape and its protected flag, safe-first.</summary>
[Trait("Level", "Unit")]
public sealed class FieldTypeGuesserTests
{
    private const string _seed = "JBSWY3DPEHPK3PXP";
    private const string _privateKey = "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAA\n-----END OPENSSH PRIVATE KEY-----";
    private const string _certificate = "-----BEGIN CERTIFICATE-----\nMIIBszCCAVmgAwIBAgIU\n-----END CERTIFICATE-----";
    private const string _publicKey = "-----BEGIN PUBLIC KEY-----\nMFkwEwYHKoZIzj0CAQYI\n-----END PUBLIC KEY-----";

    // {"alg":"HS256","typ":"JWT"} . {"sub":"1"} . signature
    private const string _jwt = "eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9.eyJzdWIiOiIxIn0.c2lnbmF0dXJl";

    [Theory]
    [InlineData("otp", "anything")]
    [InlineData("TOTP Seed", "anything")]
    [InlineData("TimeOtp-Secret", "12345678901234567890")]
    [InlineData("TimeOtp-Secret-Base32", _seed)]
    public void The_fields_KeePass_apps_keep_a_setup_key_in_are_one_time_codes(string name, string value) =>
        Assert.Equal(FieldType.OneTimeCode, FieldTypeGuesser.Guess(name, value, isProtected: true));

    [Theory]
    [InlineData("TimeOtp-Length", "8")]
    [InlineData("TimeOtp-Period", "30")]
    [InlineData("TimeOtp-Algorithm", "HMAC-SHA-256")]
    public void KeePass_2s_code_settings_are_text(string name, string value) =>
        Assert.Equal(FieldType.Text, FieldTypeGuesser.Guess(name, value, isProtected: false));

    [Theory]
    [InlineData("HmacOtp-Secret", "12345678901234567890")]
    [InlineData("HmacOtp-Counter", "7")]
    [InlineData("TOTP Settings", "30;6")]
    public void Fields_keypaste_computes_no_code_from_are_secret(string name, string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, value, isProtected: false));

    [Fact]
    public void A_KeePassXC_passkey_field_is_a_passkey_even_holding_a_PEM_private_key()
    {
        Assert.Equal(FieldType.Passkey, FieldTypeGuesser.Guess("KPEX_PASSKEY_PRIVATE_KEY_PEM", _privateKey, isProtected: true));
        Assert.Equal(FieldType.Passkey, FieldTypeGuesser.Guess("KPEX_PASSKEY_RELYING_PARTY", "github.com", isProtected: false));
    }

    [Theory]
    [InlineData("{REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}")]
    [InlineData("{ref:u@t:GitHub}")]
    [InlineData("{REF:A@O:needle}")]
    [InlineData("kp:///work/Stripe?id=46C9B1FFBD4ABC4BBB260C6190BAD20C#Secret%20key")]
    [InlineData("kp:///work/Stripe#STRIPE_KEY")]
    [InlineData("kp://acme-api/dev/STRIPE_KEY")]
    public void A_whole_field_reference_is_a_reference(string value) =>
        Assert.Equal(FieldType.Reference, FieldTypeGuesser.Guess("Linked", value, isProtected: false));

    [Theory]
    [InlineData("see {REF:P@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}")]
    [InlineData("{REF:O@I:46C9B1FFBD4ABC4BBB260C6190BAD20C}")]
    [InlineData("{REF:P@I:}")]
    [InlineData("see kp:///work/Stripe#STRIPE_KEY")]
    [InlineData("kp:///work/Stripe?id=46C9#STRIPE_KEY")]
    public void A_reference_that_is_not_the_whole_value_or_not_well_formed_is_not_one(string value) =>
        Assert.NotEqual(FieldType.Reference, FieldTypeGuesser.Guess("Linked", value, isProtected: false));

    [Fact]
    public void An_otpauth_totp_uri_with_a_secret_is_a_one_time_code()
    {
        Assert.Equal(FieldType.OneTimeCode, FieldTypeGuesser.Guess("Sign-in", $"otpauth://totp/GitHub:me?secret={_seed}&issuer=GitHub", isProtected: false));
        Assert.Equal(FieldType.OneTimeCode, FieldTypeGuesser.Guess("Sign-in", $"OTPAUTH://TOTP/x?issuer=a&SECRET={_seed}", isProtected: true));
    }

    [Theory]
    [InlineData("otpauth://hotp/GitHub:me?secret=JBSWY3DPEHPK3PXP&counter=1")]
    [InlineData("otpauth://totp/GitHub:me?issuer=GitHub")]
    [InlineData("otpauth-migration://offline?data=CjEKCkhlbGxvId6tvu8")]
    public void Other_otpauth_uris_are_secret(string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Sign-in", value, isProtected: false));

    [Theory]
    [InlineData(_privateKey)]
    [InlineData("-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----")]
    [InlineData("-----BEGIN ENCRYPTED PRIVATE KEY-----\nMIIE\n-----END ENCRYPTED PRIVATE KEY-----")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nProc-Type: 4,ENCRYPTED\n\nMIIE\n-----END RSA PRIVATE KEY-----")]
    [InlineData("-----BEGIN EC PRIVATE KEY-----\nMHc\n-----END EC PRIVATE KEY-----")]
    [InlineData("PuTTY-User-Key-File-3: ssh-ed25519\nEncryption: none")]
    [InlineData("Bag Attributes\n-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----")]
    [InlineData(_certificate + "\n" + _privateKey)]
    public void A_PEM_private_key_or_a_key_with_its_certificate_is_a_private_key(string value) =>
        Assert.Equal(FieldType.PrivateKey, FieldTypeGuesser.Guess("Server", value, isProtected: false));

    [Theory]
    [InlineData(_certificate)]
    [InlineData("-----BEGIN X509 CERTIFICATE-----\nMIIB\n-----END X509 CERTIFICATE-----")]
    [InlineData("-----BEGIN CERTIFICATE REQUEST-----\nMIIB\n-----END CERTIFICATE REQUEST-----")]
    public void A_PEM_certificate_is_a_certificate(string value) =>
        Assert.Equal(FieldType.Certificate, FieldTypeGuesser.Guess("Server", value, isProtected: false));

    [Fact]
    public void A_PEM_public_key_is_text_unless_protected()
    {
        Assert.Equal(FieldType.Text, FieldTypeGuesser.Guess("Signing key", _publicKey, isProtected: false));
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Signing key", _publicKey, isProtected: true));
    }

    [Theory]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("github_pat_11ABCDEFG0123456789_abcdefghijklmnop")]
    [InlineData("sk-ant-api03-abcdefghijklmnopqrstu")]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    public void A_token_with_a_known_prefix_is_secret_even_unprotected_under_a_plain_name(string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Host", value, isProtected: false));

    [Fact]
    public void A_JWT_is_secret_and_a_dotted_version_is_not_taken_for_one()
    {
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Host", _jwt, isProtected: false));
        Assert.Equal(FieldType.Text, FieldTypeGuesser.Guess("Host", "1.2.3", isProtected: false));
        Assert.Equal(FieldType.Text, FieldTypeGuesser.Guess("Host", "api.example.com", isProtected: false));
    }

    [Theory]
    [InlineData("postgres://app:hunter2@db.internal:5432/app")]
    [InlineData("amqp://guest:guest@rabbit/")]
    [InlineData("https://user:pw@example.com/path")]
    [InlineData("Server=db;User Id=app;Password=hunter2;")]
    [InlineData("Host=db;Pwd=hunter2")]
    public void A_connection_string_with_a_password_is_secret_never_a_url(string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Server", value, isProtected: false));

    [Theory]
    [InlineData("Repository", "https://ghp_abc123@github.com/o/r.git")]
    [InlineData("Error reporting", "https://abc123@o1.ingest.sentry.io/1")]
    [InlineData("Database", "admin:hunter2@db.example.com")]
    [InlineData("Contact", "me:x@example.com")]
    [InlineData("Contact", "https://me@example.com")]
    public void A_value_with_user_info_is_secret_never_an_email_or_url(string name, string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, value, isProtected: false));

    [Theory]
    [InlineData("https://hooks.slack.com/services/T0EXAMPLE/B0EXAMPLE/test_1234_EFGH_5678_ijkl_example")]
    [InlineData("https://bucket.s3.amazonaws.com/report.pdf?X-Amz-Algorithm=AWS4-HMAC-SHA256&X-Amz-Signature=abc123")]
    [InlineData("https://api.example.com/v1/items?api_key=abc123")]
    public void A_web_address_that_may_carry_a_credential_is_secret(string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Endpoint", value, isProtected: false));

    [Theory]
    [InlineData("https://github.com/acme")]
    [InlineData("https://docs.example.com/guides/getting-started")]
    public void A_plain_web_address_is_a_url(string value) =>
        Assert.Equal(FieldType.Url, FieldTypeGuesser.Guess("Endpoint", value, isProtected: false));

    [Theory]
    [InlineData("GITHUB_2FA", _seed)]
    [InlineData("MFA seed", "jbsw y3dp ehpk 3pxp")]
    [InlineData("Authenticator", "JBSW-Y3DP-EHPK-3PXP")]
    [InlineData("backup totp", "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ")]
    [InlineData("otp key", "JBSWY3DPEHPK3PXP====")]
    public void A_base32_setup_key_under_a_name_that_says_so_is_a_one_time_code(string name, string value) =>
        Assert.Equal(FieldType.OneTimeCode, FieldTypeGuesser.Guess(name, value, isProtected: false));

    [Fact]
    public void A_base32_value_under_any_other_name_is_secret()
    {
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Region", _seed, isProtected: false));
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess("Part number", "ABCDEFGH23456723", isProtected: false));
    }

    [Theory]
    [InlineData("JBSWY3DPEHPK3PX")]          // 15 characters
    [InlineData("JBSWY3DPEHPK3PXPA")]        // 17: a length no whole number of bytes encodes to
    [InlineData("ABCDEFGHIJKLMNOP")]         // no digit
    [InlineData("JBSWY3DPEHPK3PX1")]         // 1 is not base32
    [InlineData("123 456")]                  // a code, not a key
    public void A_value_that_is_not_a_base32_setup_key_is_not_a_one_time_code(string value) =>
        Assert.NotEqual(FieldType.OneTimeCode, FieldTypeGuesser.Guess("GITHUB_2FA", value, isProtected: false));

    [Theory]
    [InlineData("Login page", "https://example.com/sign-in", FieldType.Url)]
    [InlineData("Docs", "http://localhost:8080", FieldType.Url)]
    [InlineData("Contact", "me@example.com", FieldType.Email)]
    [InlineData("Contact", "first.last+tag@mail.example.co.uk", FieldType.Email)]
    [InlineData("Renewal", "2027-01-31", FieldType.Date)]
    [InlineData("Enabled", "true", FieldType.Checkbox)]
    [InlineData("Enabled", "false", FieldType.Checkbox)]
    [InlineData("Remarks", "line one\nline two", FieldType.Note)]
    [InlineData("Host", "db.internal", FieldType.Text)]
    [InlineData("Public key", "ssh-ed25519 AAAAC3Nz", FieldType.Text)]
    [InlineData("Expiration date", "2027-01", FieldType.Text)]
    public void An_unprotected_value_that_proves_a_shown_type_takes_it(string name, string value, FieldType type) =>
        Assert.Equal(type, FieldTypeGuesser.Guess(name, value, isProtected: false));

    /// <summary>A Checkbox keeps only <c>true</c> or <c>false</c>, so another spelling is never guessed one and a run gets it as written.</summary>
    [Theory]
    [InlineData("TRUE")]
    [InlineData("True")]
    [InlineData("False")]
    public void Only_exact_true_or_false_is_guessed_a_checkbox(string value) =>
        Assert.NotEqual(FieldType.Checkbox, FieldTypeGuesser.Guess("Enabled", value, isProtected: false));

    [Theory]
    [InlineData("Login page", "https://example.com/sign-in")]
    [InlineData("Contact", "me@example.com")]
    [InlineData("Renewal", "2027-01-31")]
    [InlineData("Enabled", "true")]
    [InlineData("Remarks", "line one\nline two")]
    [InlineData("Host", "db.internal")]
    public void A_protected_field_is_never_guessed_a_shown_type(string name, string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, value, isProtected: true));

    [Theory]
    [InlineData("API_KEY_URL", "https://example.com/hook")]
    [InlineData("Reset password email", "me@example.com")]
    [InlineData("Token expiry", "2027-01-31")]
    [InlineData("PIN set", "true")]
    [InlineData("Recovery seed", "word word word\nword word word")]
    public void A_name_holding_a_secret_word_keeps_a_plain_looking_value_secret(string name, string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, value, isProtected: false));

    [Theory]
    [InlineData("Region", "eu-west-1")]
    [InlineData("Region", "")]
    [InlineData("", "eu")]
    [InlineData("   ", "")]
    [InlineData("Login page", "example.com/sign-in")]
    [InlineData("Contact", "me@localhost")]
    [InlineData("Renewal", "31/01/2027")]
    [InlineData("Enabled", "yes")]
    [InlineData("Remarks", "x7Kq9!mZ2#pL")]
    public void Anything_else_is_secret(string name, string value) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, value, isProtected: false));

    [Theory]
    [InlineData("NODE_ENV", "development")]
    [InlineData("NODE_ENV", "test")]
    [InlineData("NODE_ENV", "production")]
    [InlineData("APP_ENV", "staging")]
    [InlineData("APP_ENV", "production")]
    [InlineData("RAILS_ENV", "test")]
    [InlineData("RACK_ENV", "development")]
    [InlineData("PORT", "1")]
    [InlineData("PORT", "3000")]
    [InlineData("PORT", "65535")]
    [InlineData("LOG_LEVEL", "trace")]
    [InlineData("LOG_LEVEL", "warn")]
    [InlineData("LOG_LEVEL", "WARN")]
    [InlineData("LOG_LEVEL", "warning")]
    [InlineData("LOG_LEVEL", "off")]
    [InlineData("TZ", "UTC")]
    [InlineData("TZ", "Europe/Lisbon")]
    [InlineData("TZ", "America/Argentina/Buenos_Aires")]
    [InlineData("AWS_REGION", "eu-west-1")]
    [InlineData("AWS_REGION", "us-gov-west-1")]
    [InlineData("AWS_REGION", "ap-southeast-2")]
    [InlineData("AWS_DEFAULT_REGION", "us-east-1")]
    public void A_well_known_setting_holding_a_value_it_takes_is_text_and_a_secret_once_protected(string name, string value)
    {
        Assert.Equal(FieldType.Text, FieldTypeGuesser.Guess(name, value, isProtected: false));
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, value, isProtected: true));
    }

    [Theory]
    [InlineData("NODE_ENV", "prod")]
    [InlineData("NODE_ENV", "Production")]
    [InlineData("NODE_ENV", "staging")]
    [InlineData("NODE_ENV", "production-tulip92")]
    [InlineData("NODE_ENV", "production ")]
    [InlineData("NODE_ENV", "")]
    [InlineData("NODE_ENV", "kJ8sLq0vBn2xRt77")]
    [InlineData("node_env", "production")]
    [InlineData("MY_NODE_ENV", "production")]
    [InlineData("NODE_ENV_SECRET", "production")]
    [InlineData("PORT", "0")]
    [InlineData("PORT", "70000")]
    [InlineData("PORT", "03000")]
    [InlineData("PORT", "+3000")]
    [InlineData("PORT", "3000,tulip92")]
    [InlineData("PORT", "3000 # web")]
    [InlineData("PORT", " 3000 ")]
    [InlineData("PORT", "3000\n4000")]
    [InlineData("PORT", "\uFF13\uFF10\uFF10\uFF10")]
    [InlineData("PORT", "48213907")]
    [InlineData("PORT", "kJ8sLq0vBn2xRt77")]
    [InlineData("DB_PORT", "5432")]
    [InlineData("PIN_PORT", "4711")]
    [InlineData("PORT_KNOCK", "7000")]
    [InlineData("PASSPORT", "4711")]
    [InlineData("EXPORT", "3000")]
    [InlineData("LOG_LEVEL", "5")]
    [InlineData("LOG_LEVEL", "info:tulip92")]
    [InlineData("LOG_LEVEL", "kJ8sLq0vBn2xRt77")]
    [InlineData("LOGLEVEL", "info")]
    [InlineData("RAILS_ENV", "kJ8sLq0vBn2xRt77")]
    [InlineData("TZ", "tulip92")]
    [InlineData("TZ", "Europe/Tulip")]
    [InlineData("TZ", "europe/lisbon")]
    [InlineData("TZ", "Europe/")]
    [InlineData("TZ", "../../etc/passwd")]
    [InlineData("TZ", "kJ8sLq0vBn2xRt77")]
    [InlineData("TIMEZONE", "Europe/Lisbon")]
    [InlineData("AWS_REGION", "eu-west-1-tulip92")]
    [InlineData("AWS_REGION", "tulip-anchor-92")]
    [InlineData("AWS_REGION", "us-tulip-9")]
    [InlineData("AWS_REGION", "eu-west-1\n")]
    [InlineData("AWS_REGION", "kJ8sLq0vBn2xRt77")]
    [InlineData("REGION", "eu-west-1")]
    public void A_well_known_setting_holding_anything_else_or_a_name_like_one_is_never_shown(string name, string value) =>
        Assert.Contains(FieldTypeGuesser.Guess(name, value, isProtected: false), new[] { FieldType.Secret, FieldType.Note });

    [Theory]
    [InlineData("GITHUB_TOKEN")]
    [InlineData("apiKey")]
    [InlineData("db-password")]
    [InlineData("Admin PWD")]
    [InlineData("Card PIN")]
    [InlineData("CVV")]
    [InlineData("mnemonic")]
    [InlineData("Authorization")]
    [InlineData("Credentials")]
    [InlineData("PRIVATE_SSH")]
    [InlineData("client cert")]
    public void A_new_field_named_like_a_secret_starts_secret(string name) =>
        Assert.Equal(FieldType.Secret, FieldTypeGuesser.Guess(name, string.Empty, isProtected: false));

    [Theory]
    [InlineData("Host")]
    [InlineData("Email")]
    [InlineData("Public key")]
    [InlineData("Expiration date")]
    public void A_new_field_with_a_known_plain_name_starts_text(string name) =>
        Assert.Equal(FieldType.Text, FieldTypeGuesser.Guess(name, string.Empty, isProtected: false));
}
