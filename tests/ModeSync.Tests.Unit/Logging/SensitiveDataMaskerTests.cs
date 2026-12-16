using ModeSync.Api.Logging;

namespace ModeSync.Tests.Unit.Logging;

public class SensitiveDataMaskerTests
{
    [Theory]
    [InlineData("user yaroslav.test@example.com signed in", "user y***@example.com signed in")]
    [InlineData("a@b.ua", "a***@b.ua")]
    [InlineData("Authorization: Bearer abc.def-123", "Authorization: Bearer ***")]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxIn0.sig_part-1", "token ***token***")]
    public void Masks_emails_and_tokens(string input, string expected) =>
        Assert.Equal(expected, SensitiveDataMasker.Mask(input));

    [Fact]
    public void Returns_same_instance_when_nothing_to_mask()
    {
        const string text = "GET /v1/tasks responded 200";

        Assert.Same(text, SensitiveDataMasker.Mask(text));
    }
}
