using System.Text.Json;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.GameTask.IntelligentTask;
using Microsoft.Extensions.Time.Testing;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.IntelligentTaskTests;

public sealed class ObservationBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 1, 2, 3, TimeSpan.Zero);

    [Fact]
    public async Task SyntheticObservationFlowsIntoJsonlAndFrameIsReleased()
    {
        var ocr = new ControlledOcr(_ => Result("世界任务", "与凯瑟琳对话", "85m", "高处"));
        var builder = new ObservationBuilder(ocr, new FakeTimeProvider(Now));
        var mat = SyntheticFrame();
        var observation = builder.Build(() => mat, "episode-test", 2, 0, default,
            _ => true, _ => false);

        Assert.True(mat.IsDisposed);
        Assert.Equal(Now, observation.ObservedAtUtc);
        Assert.Equal("ok", observation.Status);
        Assert.Equal("talk", observation.Quest!.Type);
        Assert.Equal("凯瑟琳", observation.Quest.Target);
        Assert.Equal(85, observation.Quest.DistanceM);
        Assert.Equal("higher", observation.Quest.VerticalRelation);
        Assert.False(observation.Dialogue.Active);
        Assert.NotEmpty(observation.PreviewPng!);
        Assert.Equal(380, ocr.LastWidth);
        Assert.Equal(130, ocr.LastHeight);

        using var directory = new IntelligentTaskTestDirectory();
        await using var recorder = new EpisodeRecorder(directory.Path, "episode-test", new FakeTimeProvider(Now));
        await recorder.AppendObservationAsync(observation);
        await recorder.DisposeAsync();
        using var document = JsonDocument.Parse(File.ReadAllLines(recorder.FilePath).Single());
        var jsonObservation = document.RootElement.GetProperty("observation");
        Assert.Equal(1, jsonObservation.GetProperty("sequence").GetInt64());
        Assert.Equal("凯瑟琳", jsonObservation.GetProperty("quest").GetProperty("target").GetString());
        Assert.False(jsonObservation.TryGetProperty("preview_png", out _));
    }

    [Fact]
    public void MissingMainUiAndDialogueEvidenceDoesNotMeanDialogueEnded()
    {
        var builder = new ObservationBuilder(new ControlledOcr(_ => Result()), new FakeTimeProvider(Now));
        var mat = SyntheticFrame();
        var observation = builder.Build(() => mat, "episode-test", 1, 1, default,
            _ => false, _ => false);

        Assert.True(mat.IsDisposed);
        Assert.Null(observation.Dialogue.Active);
        Assert.Equal("insufficient-ui-evidence", observation.Dialogue.Reason);
        Assert.Equal("insufficient_evidence", observation.Status);
    }

    [Fact]
    public void OcrExceptionReturnsManagedErrorAndReleasesFrame()
    {
        var builder = new ObservationBuilder(new ControlledOcr(_ => throw new InvalidOperationException("OCR failed")),
            new FakeTimeProvider(Now));
        var mat = SyntheticFrame();
        var observation = builder.Build(() => mat, "episode-test", 1, 1, default,
            _ => true, _ => true);

        Assert.True(mat.IsDisposed);
        Assert.Equal("error", observation.Status);
        Assert.Equal(nameof(InvalidOperationException), observation.Error);
        Assert.True(observation.Dialogue.Active);
        Assert.NotEmpty(observation.PreviewPng!);
    }

    [Fact]
    public void CancellationImmediatelyAfterOcrReleasesFrame()
    {
        using var cancellation = new CancellationTokenSource();
        var ocr = new ControlledOcr(_ =>
        {
            cancellation.Cancel();
            return Result("前往蒙德城");
        });
        var builder = new ObservationBuilder(ocr, new FakeTimeProvider(Now));
        var mat = SyntheticFrame();

        Assert.ThrowsAny<OperationCanceledException>(() => builder.Build(() => mat, "episode-test", 1, 1,
            cancellation.Token, _ => true, _ => false));
        Assert.True(mat.IsDisposed);
    }

    [Fact]
    public void DialogueKeepsLastObjectiveAndMarksItStale()
    {
        var firstFrame = true;
        var builder = new ObservationBuilder(new ControlledOcr(_ => firstFrame ? Result("与凯瑟琳对话") : Result()),
            new FakeTimeProvider(Now));

        var normal = builder.Build(SyntheticFrame, "episode-test", 1, 0, default, _ => true, _ => false);
        Assert.False(normal.Quest!.Stale);
        Assert.Equal("talk", normal.Quest.Type);

        firstFrame = false;
        var dialogue = builder.Build(SyntheticFrame, "episode-test", 1, 1, default, _ => false, _ => true);

        Assert.True(dialogue.Dialogue.Active);
        Assert.Equal("talk-ui", dialogue.Dialogue.Reason);
        Assert.Equal("fallback", dialogue.Status);
        Assert.Equal("dialogue-carried-over", dialogue.Reason);
        Assert.True(dialogue.Quest!.Stale);
        Assert.Equal("凯瑟琳", dialogue.Quest.Target);
    }

    [Fact]
    public void DialogueWithoutCachedObjectiveDoesNotInventQuest()
    {
        var builder = new ObservationBuilder(new ControlledOcr(_ => Result()), new FakeTimeProvider(Now));
        var observation = builder.Build(SyntheticFrame, "episode-test", 1, 1, default, _ => false, _ => true);

        Assert.True(observation.Dialogue.Active);
        Assert.Equal("empty", observation.Status);
        Assert.Equal("dialogue-hidden", observation.Reason);
        Assert.Null(observation.Quest);
    }

    [Fact]
    public void CarryOverDoesNotLeakAcrossGenerations()
    {
        var firstFrame = true;
        var builder = new ObservationBuilder(new ControlledOcr(_ => firstFrame ? Result("前往蒙德城") : Result()),
            new FakeTimeProvider(Now));

        builder.Build(SyntheticFrame, "episode-a", 1, 0, default, _ => true, _ => false);
        firstFrame = false;
        var nextGeneration = builder.Build(SyntheticFrame, "episode-b", 2, 0, default, _ => false, _ => true);

        Assert.Equal("empty", nextGeneration.Status);
        Assert.Null(nextGeneration.Quest);
    }

    [Fact]
    public void MenuScreenDoesNotParseQuestText()
    {
        var ocr = new ControlledOcr(_ => Result("Lv.90", "3 m"));
        var builder = new ObservationBuilder(ocr, new FakeTimeProvider(Now));
        var observation = builder.Build(SyntheticFrame, "episode-test", 1, 1, default, _ => false, _ => false);

        Assert.Null(observation.Quest);
        Assert.Equal("insufficient_evidence", observation.Status);
        Assert.Equal("non-main-ui", observation.Reason);
        Assert.Equal(0, ocr.CallCount);
    }

    [Theory]
    [InlineData("收集 3 个苹果|85m|高处", "collect", "收集#个苹果", 85d, "higher")]
    [InlineData("任务标题|解决月台另|边的敌人|已到达任务区域", "combat", "边的敌人", null, null)]
    [InlineData("任务标题|击败|丘丘人", "combat", "击败丘丘人", null, null)]
    [InlineData("任务完成|世界任务", "unknown", "", null, null)]
    [InlineData("与凯瑟琳交谈", "talk", "与凯瑟琳交谈", null, null)]
    public void QuestWatchParserPreservesObjectiveSemantics(string raw, string type, string normalized,
        double? distance, string? vertical)
    {
        var parts = ObservationBuilder.ParseMissionParts(raw.Split('|'));
        var quest = ObservationBuilder.ParseObjective(parts.Text, parts.DistanceM, parts.VerticalRelation);
        Assert.Equal(type, quest.Type);
        Assert.Equal(normalized, quest.Normalized);
        Assert.Equal(distance, quest.DistanceM);
        Assert.Equal(vertical, quest.VerticalRelation);
        if (type == "talk") Assert.Equal("凯瑟琳", quest.Target);
    }

    private static Mat SyntheticFrame() => new(1080, 1920, MatType.CV_8UC3, Scalar.Black);

    private static OcrResult Result(params string[] texts) => new(texts.Select((text, index) =>
        new OcrResultRegion(new RotatedRect(new Point2f(10, index * 20), new Size2f(10, 10), 0), text, 1)).ToArray());

    private sealed class ControlledOcr : IOcrService
    {
        private readonly Func<Mat, OcrResult> _handler;

        public ControlledOcr(Func<Mat, OcrResult> handler) => _handler = handler;

        public int LastWidth { get; private set; }
        public int LastHeight { get; private set; }
        public int CallCount { get; private set; }

        public OcrResult OcrResult(Mat mat)
        {
            CallCount++;
            LastWidth = mat.Width;
            LastHeight = mat.Height;
            return _handler(mat);
        }

        public string Ocr(Mat mat) => throw new NotSupportedException();
        public string OcrWithoutDetector(Mat mat) => throw new NotSupportedException();
        public OcrRecognizerResult OcrResultWithoutDetector(Mat mat) => throw new NotSupportedException();
        public OcrRecognizerResult[] OcrResultLinesWithoutDetector(Mat[] lines) => throw new NotSupportedException();
    }
}
