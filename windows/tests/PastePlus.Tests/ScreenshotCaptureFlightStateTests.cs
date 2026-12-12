using PastePlus.Core.Presentation;
using PastePlus.Core.Settings;

namespace PastePlus.Tests;

public class ScreenshotCaptureFlightStateTests
{
    [Fact]
    public void InitialStateIsIdle()
    {
        var flight = new ScreenshotCaptureFlightState();

        Assert.False(flight.IsInFlight);
        Assert.Null(flight.ActiveToken);
        Assert.Null(flight.LatestIntent);
        Assert.Null(flight.Complete(Guid.NewGuid()));
    }

    [Fact]
    public void CoalescesInFlightRequestsAndReturnsLatestIntentOnComplete()
    {
        var flight = new ScreenshotCaptureFlightState();
        var firstToken = Guid.NewGuid();
        var firstDecision = flight.RequestStart(new ScreenshotCaptureIntent(AutoOpenOcr: false, Preset: null), firstToken);

        Assert.Equal(ScreenshotCaptureStartDecision.Begin(firstToken), firstDecision);
        Assert.True(firstDecision.ShouldBegin);
        Assert.False(firstDecision.IsCoalesced);
        Assert.True(flight.IsInFlight);
        Assert.Equal(firstToken, flight.ActiveToken);

        var copyPreset = new ScreenshotQuickPreset
        {
            Name = "Copy",
            Action = ScreenshotPostSelectionAction.Copy,
            ApplyStyle = false,
        };
        var secondToken = Guid.NewGuid();
        var secondDecision = flight.RequestStart(new ScreenshotCaptureIntent(AutoOpenOcr: true, Preset: copyPreset), secondToken);

        Assert.Equal(ScreenshotCaptureStartDecision.Coalesced(firstToken), secondDecision);
        Assert.False(secondDecision.ShouldBegin);
        Assert.True(secondDecision.IsCoalesced);
        Assert.True(flight.IsInFlight);
        Assert.Equal(firstToken, flight.ActiveToken);
        Assert.Equal(new ScreenshotCaptureIntent(AutoOpenOcr: true, Preset: copyPreset), flight.LatestIntent);

        // 连续多次重复触发只保留最后一次意图
        var pinPreset = new ScreenshotQuickPreset
        {
            Name = "Pin",
            Action = ScreenshotPostSelectionAction.Pin,
            ApplyStyle = true,
        };
        var thirdDecision = flight.RequestStart(new ScreenshotCaptureIntent(AutoOpenOcr: false, Preset: pinPreset));
        Assert.Equal(ScreenshotCaptureStartDecision.Coalesced(firstToken), thirdDecision);

        // 过期或无关令牌不能完成或清理当前在途抓屏
        Assert.Null(flight.Complete(secondToken));
        Assert.True(flight.IsInFlight);
        flight.FinishIfMatching(secondToken);
        Assert.True(flight.IsInFlight);

        // 活跃令牌完成时返回最后一次合并意图并回到空闲态
        var completed = flight.Complete(firstToken);
        Assert.Equal(new ScreenshotCaptureIntent(AutoOpenOcr: false, Preset: pinPreset), completed);
        Assert.False(flight.IsInFlight);
        Assert.Null(flight.ActiveToken);
        Assert.Null(flight.LatestIntent);

        // 重复 Complete 同一令牌返回 null
        Assert.Null(flight.Complete(firstToken));
    }

    [Fact]
    public void CancelInvalidatesInFlightTokenAndAllowsImmediateRestart()
    {
        var flight = new ScreenshotCaptureFlightState();
        var firstToken = Guid.NewGuid();
        Assert.Equal(
            ScreenshotCaptureStartDecision.Begin(firstToken),
            flight.RequestStart(new ScreenshotCaptureIntent(AutoOpenOcr: false), firstToken));

        flight.Cancel();
        Assert.False(flight.IsInFlight);
        Assert.Null(flight.ActiveToken);
        Assert.Null(flight.LatestIntent);
        Assert.Null(flight.Complete(firstToken));

        var secondToken = Guid.NewGuid();
        var restartDecision = flight.RequestStart(new ScreenshotCaptureIntent(AutoOpenOcr: true), secondToken);
        Assert.Equal(ScreenshotCaptureStartDecision.Begin(secondToken), restartDecision);
        Assert.True(flight.IsInFlight);

        // 旧令牌 FinishIfMatching 不会误伤新会话
        flight.FinishIfMatching(firstToken);
        Assert.True(flight.IsInFlight);
        Assert.Equal(secondToken, flight.ActiveToken);

        // 匹配令牌 FinishIfMatching 正确释放会话
        flight.FinishIfMatching(secondToken);
        Assert.False(flight.IsInFlight);
        Assert.Null(flight.ActiveToken);
        Assert.Null(flight.LatestIntent);
    }

    [Fact]
    public void RequestStartGeneratesDistinctTokensAndRejectsNullIntent()
    {
        var flight = new ScreenshotCaptureFlightState();
        Assert.Throws<ArgumentNullException>(() => flight.RequestStart(null!));

        var first = flight.RequestStart(new ScreenshotCaptureIntent());
        Assert.NotEqual(Guid.Empty, first.Token);
        flight.FinishIfMatching(first.Token);

        var second = flight.RequestStart(new ScreenshotCaptureIntent(AutoOpenOcr: true));
        Assert.NotEqual(Guid.Empty, second.Token);
        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal(new ScreenshotCaptureIntent(AutoOpenOcr: true), flight.Complete(second.Token));
    }

    [Fact]
    public void PostSelectionActionSupportsOcrTranslateRecordAndCompatibility()
    {
        var defaultIntent = new ScreenshotCaptureIntent();
        Assert.Equal(ScreenshotCapturePostSelectionAction.None, defaultIntent.PostSelectionAction);
        Assert.False(defaultIntent.AutoOpenOcr);
        Assert.Null(defaultIntent.Preset);

        var ocrFromBool = new ScreenshotCaptureIntent(AutoOpenOcr: true);
        var ocrFromEnum = new ScreenshotCaptureIntent(ScreenshotCapturePostSelectionAction.Ocr);
        Assert.Equal(ocrFromEnum, ocrFromBool);
        Assert.True(ocrFromEnum.AutoOpenOcr);

        var flight = new ScreenshotCaptureFlightState();
        var firstToken = Guid.NewGuid();
        var beginDecision = flight.RequestStart(
            new ScreenshotCaptureIntent(ScreenshotCapturePostSelectionAction.Translate),
            firstToken);
        Assert.Equal(ScreenshotCaptureStartDecision.Begin(firstToken), beginDecision);

        var coalescedRecord = flight.RequestStart(
            new ScreenshotCaptureIntent(ScreenshotCapturePostSelectionAction.Record));
        Assert.Equal(ScreenshotCaptureStartDecision.Coalesced(firstToken), coalescedRecord);
        Assert.Equal(ScreenshotCapturePostSelectionAction.Record, flight.LatestIntent?.PostSelectionAction);

        var coalescedTranslate = flight.RequestStart(
            new ScreenshotCaptureIntent(ScreenshotCapturePostSelectionAction.Translate));
        Assert.Equal(ScreenshotCaptureStartDecision.Coalesced(firstToken), coalescedTranslate);

        var completed = flight.Complete(firstToken);
        Assert.Equal(new ScreenshotCaptureIntent(ScreenshotCapturePostSelectionAction.Translate), completed);
        Assert.False(completed!.AutoOpenOcr);
    }
}
