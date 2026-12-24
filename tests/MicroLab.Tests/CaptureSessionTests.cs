using MicroLab.Camera.Simulated;
using MicroLab.Capture;
using MicroLab.Core;
using MicroLab.Recording;

namespace MicroLab.Tests;

public class CaptureSessionTests
{
    private static CaptureSession NewSession(out string dir, SimulatedCameraOptions? opt = null)
    {
        dir = Helpers.TempDir();
        return new CaptureSession([new SimulatedCameraProvider(opt)], new CaptureSettings { OutputDirectory = dir });
    }

    [Fact]
    public void OpensWithSmallestResolutionAtLeastFullHd()
    {
        using var s = NewSession(out _);
        var cam = s.Open(s.FindCameras()[0]);
        Assert.Equal(new Resolution(1, 1920, 1080), cam.CurrentResolution);
        Assert.True(s.MinResolutionSupported);
        Assert.DoesNotContain(s.Resolutions, r => r.Width < 1920);
        Assert.Equal(1920, Helpers.WaitFrame(cam).Width);
    }

    [Fact]
    public void WarnsWhenCameraIsBelowMinimum()
    {
        var opt = new SimulatedCameraOptions { Resolutions = [(640, 480), (1280, 720)] };
        using var s = NewSession(out _, opt);
        var cam = s.Open(s.FindCameras()[0]);
        Assert.False(s.MinResolutionSupported);
        Assert.Equal(640, cam.CurrentResolution!.Value.Width);
    }

    [Fact]
    public void SnapshotCreatesPng()
    {
        using var s = NewSession(out var dir);
        Helpers.WaitFrame(s.Open(s.FindCameras()[0]));
        var path = s.Snapshot();
        Assert.StartsWith(dir, path);
        Assert.EndsWith(".png", path);
        Assert.True(new FileInfo(path).Length > 1000);
    }

    [Fact]
    public void CapturePhotoFrameWaitsForFirstFrameAfterCameraOpen()
    {
        using var session = new CaptureSession([new SimulatedCameraProvider()], new CaptureSettings());
        var camera = session.Open(session.FindCameras()[0]);

        using FrameLease photo = session.CapturePhotoFrame();

        Assert.True(photo.Frame.Width > 0);
        Assert.True(photo.Frame.Height > 0);
        Assert.Equal(camera.CurrentResolution?.Width, photo.Frame.Width);
        Assert.Equal(camera.CurrentResolution?.Height, photo.Frame.Height);
    }

    [Fact]
    public void PhotoResolutionIsUsedThenVideoResolutionIsRestored()
    {
        var settings = new CaptureSettings
        {
            PhotoResolution = new Resolution(0, 1280, 720),
            SnapshotPrefix = "test-snap",
        };
        var dir = Helpers.TempDir();
        settings.SnapshotDirectory = dir;
        using var session = new CaptureSession([new SimulatedCameraProvider()], settings);
        var camera = session.Open(session.FindCameras()[0]);
        Helpers.WaitFrame(camera);
        var videoResolution = camera.CurrentResolution;

        using var photoLease = session.CapturePhotoFrame();
        var photo = photoLease.Frame;

        Assert.Equal(1280, photo.Width);
        Assert.Equal(videoResolution, camera.CurrentResolution);
        var path = session.Snapshot();
        Assert.StartsWith(Path.Combine(dir, "test-snap_"), path);
        Assert.True(new FileInfo(path).Length > 1000);
    }

    [FfmpegFact]
    public void RecordsAndBlocksResolutionChange()
    {
        using var s = NewSession(out var dir);
        var cam = s.Open(s.FindCameras()[0]);
        Helpers.WaitFrame(cam);
        s.StartRecording();
        Assert.True(s.IsRecording);
        Assert.Throws<InvalidOperationException>(() => s.ChangeResolution(s.Resolutions[^1]));
        Thread.Sleep(2000);
        var r = s.StopRecording();
        Assert.False(s.IsRecording);
        Assert.StartsWith(Path.Combine(dir, "video_"), r.Path);
        Assert.InRange(r.Duration.TotalSeconds, 1.6, 2.6);
        double probed = VideoRecorderTests.ProbeDuration(r.Path);
        if (probed > 0) Assert.InRange(probed, 1.6, 2.7);
        s.ChangeResolution(s.Resolutions[^1]);
        Assert.True(Helpers.WaitUntil(() =>
        {
            using var lease = cam.AcquireLatestFrame();
            return lease?.Frame.Width == 3840;
        }));
    }

    [Fact]
    public async Task ReconnectsCameraAutomaticallyAfterFault()
    {
        using var session = NewSession(out _);
        var original = (SimulatedCamera)session.Open(session.FindCameras()[0]);
        Helpers.WaitFrame(original);
        var reconnected = new TaskCompletionSource<ICamera>(TaskCreationOptions.RunContinuationsAsynchronously);
        session.CameraReconnected += (_, e) => reconnected.TrySetResult(e.Camera);

        original.SimulateFault();

        var completed = await Task.WhenAny(reconnected.Task, Task.Delay(TimeSpan.FromSeconds(8)));
        Assert.Same(reconnected.Task, completed);
        var replacement = await reconnected.Task;
        Assert.NotSame(original, replacement);
        Assert.Same(replacement, session.Camera);
        Assert.False(session.IsReconnecting);
        Assert.True(Helpers.WaitUntil(() =>
        {
            using var lease = replacement.AcquireLatestFrame();
            return lease is not null;
        }));
    }

    [FfmpegFact]
    public void CameraFaultStopsRecording()
    {
        using var s = NewSession(out _);
        var cam = (SimulatedCamera)s.Open(s.FindCameras()[0]);
        Helpers.WaitFrame(cam);
        CameraFault? fault = null;
        s.CameraFaulted += (_, f) => fault = f;
        s.StartRecording();
        Thread.Sleep(500);
        cam.SimulateFault();
        Assert.True(Helpers.WaitUntil(() => fault is not null));
        Assert.False(s.IsRecording);
    }
}
