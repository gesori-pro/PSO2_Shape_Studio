using System.Numerics;
using Avalonia;
using Avalonia.Input;
using Pso2ShapeStudio.Rigging;

namespace Pso2ShapeStudio.App.Rendering;

// Orbit camera state and pointer interaction. Pure math and input - the
// only rendering side effect is requesting the next frame.
public sealed partial class ModelViewport
{
    private const float VerticalFov = MathF.PI / 4;
    private const float DefaultYaw = -0.55f;
    private const float DefaultPitch = 0.08f;
    private const float DefaultDistance = 2.6f;
    private static readonly Vector3 DefaultFocus = new(0, 0.83f, 0);

    private Vector3 _focus = DefaultFocus;
    private float _yaw = DefaultYaw;
    private float _pitch = DefaultPitch;
    private float _distance = DefaultDistance;
    private float _modelYaw;
    private Point _lastPointer;
    private PointerMode _pointerMode;

    public bool BeginCameraInteraction(
        Point position,
        PointerPointProperties properties,
        KeyModifiers modifiers)
    {
        if (properties.PointerUpdateKind == PointerUpdateKind.MiddleButtonPressed ||
            properties.IsMiddleButtonPressed)
        {
            ResetCamera();
            return true;
        }

        var leftPressed =
            properties.PointerUpdateKind == PointerUpdateKind.LeftButtonPressed ||
            properties.IsLeftButtonPressed;
        var rightPressed =
            properties.PointerUpdateKind == PointerUpdateKind.RightButtonPressed ||
            properties.IsRightButtonPressed;
        _pointerMode = modifiers.HasFlag(KeyModifiers.Control) && (leftPressed || rightPressed)
            ? PointerMode.VerticalMove
            : rightPressed
                ? PointerMode.ModelRotate
                : leftPressed
                    ? PointerMode.CameraRotate
                    : PointerMode.None;
        if (_pointerMode != PointerMode.None)
        {
            _lastPointer = position;
            ReportCameraState();
        }

        return _pointerMode != PointerMode.None;
    }

    public bool UpdateCameraInteraction(Point current)
    {
        if (_pointerMode == PointerMode.None)
        {
            return false;
        }

        var dx = (float)(current.X - _lastPointer.X);
        var dy = (float)(current.Y - _lastPointer.Y);
        _lastPointer = current;

        if (_pointerMode == PointerMode.CameraRotate)
        {
            _yaw -= dx * 0.008f;
            _pitch = Math.Clamp(_pitch + dy * 0.008f, -1.45f, 1.45f);
        }
        else if (_pointerMode == PointerMode.ModelRotate)
        {
            _modelYaw = MathF.IEEERemainder(_modelYaw + dx * 0.008f, MathF.Tau);
        }
        else if (_pointerMode == PointerMode.VerticalMove)
        {
            _focus.Y += dy * (_distance * 0.0015f);
        }

        RequestNextFrameRendering();
        ReportCameraState();
        return true;
    }

    public bool EndCameraInteraction()
    {
        var wasActive = _pointerMode != PointerMode.None;
        _pointerMode = PointerMode.None;
        return wasActive;
    }

    public void ZoomCamera(double delta)
    {
        _distance = Math.Clamp(_distance * MathF.Pow(0.88f, (float)delta), 0.25f, 20f);
        RequestNextFrameRendering();
        ReportCameraState();
    }

    public void FocusFace(Vector3 head)
    {
        _focus = head + new Vector3(0, 0.054f + Volatile.Read(ref _groundLift), 0);
        _yaw = _pitch = _modelYaw = 0;
        _distance = 0.52f;
        RequestNextFrameRendering();
        ReportCameraState();
    }

    public void ResetCamera()
    {
        _focus = DefaultFocus;
        _yaw = DefaultYaw;
        _pitch = DefaultPitch;
        _distance = DefaultDistance;
        _modelYaw = 0f;
        if (FrameCharacter && _pendingSkinMatrices.Length != 0) FitVisibleParts();
        RequestNextFrameRendering();
        ReportCameraState();
    }

    public bool FrameCharacter { get; set; }

    private void FitVisibleParts()
    {
        // Project the posed vertices onto the camera axes so tall CASTs and wide accessories fit.
        var view = Matrix4x4.CreateLookAt(CameraPosition() - _focus, Vector3.Zero, Vector3.UnitY);
        var min = new Vector3(float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity);
        var transform = ModelTransform();
        foreach (var mesh in _pendingModels.SelectMany(m => m.Meshes))
        {
            if (!IsMeshPartVisible(mesh.Part, _hiddenMeshPartMask) ||
                mesh.Palette.Any(i => (uint)i >= _pendingSkinMatrices.Length)) continue;
            for (var i = 0; i < mesh.VertexCount; i++)
            {
                var position = CpuSkinning.TransformPosition(mesh.Positions[i], mesh.Weights[i],
                    mesh.PaletteIndices[i], mesh.Palette, _pendingSkinMatrices);
                var point = Vector3.TransformNormal(Vector3.Transform(position, transform), view);
                min = Vector3.Min(min, point);
                max = Vector3.Max(max, point);
            }
        }
        if (!float.IsFinite(max.Y) || max.Y <= min.Y) return;
        var aspect = (float)(Bounds.Width / Math.Max(Bounds.Height, 1));
        var extent = Math.Max(max.Y - min.Y, (max.X - min.X) / Math.Max(aspect, 0.1f));
        _focus = Vector3.TransformNormal((min + max) / 2, Matrix4x4.Transpose(view));
        _distance = Math.Clamp(0.55f * extent / MathF.Tan(VerticalFov / 2) + (max.Z - min.Z) / 2, 0.25f, 20);
    }

    private void ReportCameraState() => CameraChanged?.Invoke(
        this,
        new ViewportCameraState(
            _yaw,
            _pitch,
            _focus.Y,
            _distance,
            _modelYaw,
            _pointerMode.ToString()));

    private Matrix4x4 ModelTransform() => Matrix4x4.CreateRotationY(_modelYaw) *
        Matrix4x4.CreateTranslation(0f, Volatile.Read(ref _groundLift), 0f);

    public Point? ProjectBone(Vector3 world)
    {
        var size = Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return null;
        var clip = Vector4.Transform(new Vector4(world, 1),
            ModelTransform() * BuildViewProjection((float)(size.Width / size.Height)));
        if (clip.W <= 0 || clip.Z < 0 || clip.Z > clip.W ||
            Math.Abs(clip.X) > clip.W || Math.Abs(clip.Y) > clip.W) return null;
        return new Point((1 + clip.X / clip.W) * size.Width / 2,
            (1 - clip.Y / clip.W) * size.Height / 2);
    }

    private Matrix4x4 BuildViewProjection(float aspect)
    {
        var view = Matrix4x4.CreateLookAt(CameraPosition(), _focus, Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(
            VerticalFov,
            Math.Max(aspect, 0.01f),
            0.01f,
            100f);
        return view * projection;
    }

    private Vector3 CameraPosition()
    {
        var horizontal = MathF.Cos(_pitch) * _distance;
        return _focus + new Vector3(
            MathF.Sin(_yaw) * horizontal,
            MathF.Sin(_pitch) * _distance,
            MathF.Cos(_yaw) * horizontal);
    }

    private enum PointerMode
    {
        None,
        CameraRotate,
        ModelRotate,
        VerticalMove,
    }
}
