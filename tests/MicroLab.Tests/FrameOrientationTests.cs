using MicroLab.Camera.Simulated;
using MicroLab.Capture;
using MicroLab.Core;

namespace MicroLab.Tests;

public class FrameOrientationTests
{
    [Fact]
    public void IdentityDoesNotChangeBuffer()
    {
        byte[] data = [1, 2, 3, 4];
        FrameOrientationTransform.Apply(default, data, 1, 1, 4, PixelFormat.Bgr32);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, data);
    }

    [Fact]
    public void HorizontalFlipSwapsLeftAndRightPixels()
    {
        byte[] data = [1, 2, 3, 4, 5, 6, 7, 8];
        FrameOrientationTransform.Apply(new FrameOrientation(false, true, false), data, 2, 1, 8, PixelFormat.Bgr32);
        Assert.Equal(new byte[] { 5, 6, 7, 8, 1, 2, 3, 4 }, data);
    }

    [Fact]
    public void VerticalFlipSwapsRowsAndLeavesStridePadding()
    {
        byte[] data = [1, 9, 9, 2, 8, 8];
        FrameOrientationTransform.Apply(new FrameOrientation(false, false, true), data, 1, 2, 3, PixelFormat.Gray8);
        Assert.Equal(new byte[] { 2, 9, 9, 1, 8, 8 }, data);
    }

    [Fact]
    public void Rotate180MovesCornerToOpposite()
    {
        byte[] data = [1, 2, 3, 4];
        FrameOrientationTransform.Apply(new FrameOrientation(true, false, false), data, 2, 2, 2, PixelFormat.Gray8);
        Assert.Equal(new byte[] { 4, 3, 2, 1 }, data);
    }

    [Fact]
    public void Bgr24FlipKeepsChannelOrder()
    {
        byte[] data = [10, 20, 30, 40, 50, 60];
        FrameOrientationTransform.Apply(new FrameOrientation(false, true, false), data, 2, 1, 6, PixelFormat.Bgr24);
        Assert.Equal(new byte[] { 40, 50, 60, 10, 20, 30 }, data);
    }

    [Fact]
    public void OddWidthBgr24KeepsMiddlePixel()
    {
        byte[] data = [1, 2, 3, 4, 5, 6, 7, 8, 9];
        FrameOrientationTransform.Apply(new FrameOrientation(false, true, false), data, 3, 1, 9, PixelFormat.Bgr24);
        Assert.Equal(new byte[] { 7, 8, 9, 4, 5, 6, 1, 2, 3 }, data);
    }

    [Fact]
    public void HorizontalPlusVerticalEqualsRotate180()
    {
        byte[] flipped = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        byte[] rotated = (byte[])flipped.Clone();
        FrameOrientationTransform.Apply(new FrameOrientation(false, true, true), flipped, 2, 2, 8, PixelFormat.Bgr32);
        FrameOrientationTransform.Apply(new FrameOrientation(true, false, false), rotated, 2, 2, 8, PixelFormat.Bgr32);
        Assert.Equal(rotated, flipped);
    }

    [Fact]
    public void Rotate180PlusHorizontalEqualsVertical()
    {
        byte[] combined = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        byte[] vertical = (byte[])combined.Clone();
        FrameOrientationTransform.Apply(new FrameOrientation(true, true, false), combined, 2, 2, 8, PixelFormat.Bgr32);
        FrameOrientationTransform.Apply(new FrameOrientation(false, false, true), vertical, 2, 2, 8, PixelFormat.Bgr32);
        Assert.Equal(vertical, combined);
    }

    [Fact]
    public void AllThreeFlagsCancel()
    {
        byte[] original = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16];
        byte[] data = (byte[])original.Clone();
        FrameOrientationTransform.Apply(new FrameOrientation(true, true, true), data, 2, 2, 8, PixelFormat.Bgr32);
        Assert.Equal(original, data);
    }
}

public class CameraOrientationTests
{
    [Fact]
    public void OpenAppliesOrientationAndLaterChangeReachesCamera()
    {
        string dir = Helpers.TempDir();
        using var session = new CaptureSession([new SimulatedCameraProvider()], new CaptureSettings { OutputDirectory = dir });
        session.SetOrientation(new FrameOrientation(true, false, true));
        var camera = (SimulatedCamera)session.Open(session.FindCameras()[0]);
        Assert.Equal(new FrameOrientation(true, false, true), camera.Orientation);

        session.SetOrientation(new FrameOrientation(false, true, false));
        Assert.Equal(new FrameOrientation(false, true, false), camera.Orientation);
        Assert.Equal(camera.Orientation, session.Orientation);
    }

    [Fact]
    public void OrientedFramesKeepRequestedSize()
    {
        var provider = new SimulatedCameraProvider(new SimulatedCameraOptions
        {
            Fps = 40,
            Resolutions = [(320, 240)],
        });
        using var camera = (SimulatedCamera)provider.Open(provider.Enumerate()[0]);
        camera.Orientation = new FrameOrientation(true, true, false);
        camera.Start(camera.Info.Resolutions[0]);
        using var lease = Helpers.WaitFrameLease(camera);
        Assert.Equal(320, lease.Frame.Width);
        Assert.Equal(240, lease.Frame.Height);
        Assert.Equal(PixelFormat.Bgr32, lease.Frame.Format);
    }
}
