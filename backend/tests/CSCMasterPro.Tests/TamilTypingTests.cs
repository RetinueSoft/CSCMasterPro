using CSCMasterPro.Infrastructure.Typing;
using Microsoft.Extensions.Logging.Abstractions;

namespace CSCMasterPro.Tests;

/// English-to-Tamil typing: Google's choices are read; only a plain English word is ever sent.
public class TamilTypingTests
{
    private sealed class Recorder(string reply) : HttpMessageHandler
    {
        public List<Uri> Asked { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(reply) });
        }
    }

    [Fact]
    public void Google_choices_are_read()
    {
        Assert.Equal(["அம்மா", "அம்மை", "அம்ம"],
            TamilTypingService.Parse("""["SUCCESS",[["amma",["அம்மா","அம்மை","அம்ம"],[],{"candidate_type":[0,0,0]}]]]"""));
        Assert.Empty(TamilTypingService.Parse("""["FAILED_TO_PARSE_REQUEST_BODY"]"""));
    }

    [Fact]
    public async Task A_word_gets_tamil_choices_and_the_english_last_but_numbers_are_never_sent()
    {
        var google = new Recorder("""["SUCCESS",[["bhavani",["பவனி","பவானி"],[],{}]]]""");
        var s = new TamilTypingService(new HttpClient(google), NullLogger<TamilTypingService>.Instance);

        Assert.Equal(["பவனி", "பவானி", "bhavani"], (await s.SuggestAsync("bhavani", default)).Value);
        Assert.Contains("text=bhavani", google.Asked.Single().Query);

        // Not a word in English letters (an Aadhaar or phone number, mixed text): nothing is sent.
        Assert.Equal(["375035521165"], (await s.SuggestAsync("375035521165", default)).Value);
        Assert.Equal(["3/13"], (await s.SuggestAsync("3/13", default)).Value);
        Assert.Single(google.Asked);
    }
}
