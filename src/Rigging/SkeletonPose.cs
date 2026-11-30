using System.Numerics;
using Pso2ShapeStudio.Formats;

namespace Pso2ShapeStudio.Rigging;

public readonly record struct BoneDelta(Vector3 Scale, Vector3 Position, Quaternion Rotation)
{
    public static BoneDelta Identity { get; } = new(Vector3.One, Vector3.Zero, Quaternion.Identity);

    public bool IsIdentity =>
        Vector3.DistanceSquared(Scale, Vector3.One) < 1e-14f &&
        Position.LengthSquared() < 1e-14f &&
        MathF.Abs(Quaternion.Dot(Quaternion.Normalize(Rotation), Quaternion.Identity)) > 1f - 1e-7f;
}

public sealed class SkeletonPose
{
    private readonly AqnSkeleton _skeleton;
    private readonly BoneDelta[] _deltas;
    private readonly Matrix4x4[] _world;
    private readonly Matrix4x4[] _skin;

    public SkeletonPose(AqnSkeleton skeleton)
    {
        _skeleton = skeleton ?? throw new ArgumentNullException(nameof(skeleton));
        _deltas = Enumerable.Repeat(BoneDelta.Identity, skeleton.Bones.Count).ToArray();
        _world = new Matrix4x4[skeleton.Bones.Count];
        _skin = new Matrix4x4[skeleton.Bones.Count];
        Rebuild();
    }

    public IReadOnlyList<Matrix4x4> WorldMatrices => _world;

    public IReadOnlyList<Matrix4x4> SkinMatrices => _skin;

    public void Reset()
    {
        Array.Fill(_deltas, BoneDelta.Identity);
        Rebuild();
    }

    public void SetDelta(int boneIndex, BoneDelta delta)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(boneIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(boneIndex, _deltas.Length);
        _deltas[boneIndex] = delta with { Rotation = Quaternion.Normalize(delta.Rotation) };
    }

    public void SetDelta(string boneName, BoneDelta delta)
    {
        var index = _skeleton.Bones
            .FirstOrDefault(bone => string.Equals(bone.Name, boneName, StringComparison.OrdinalIgnoreCase))?.Index ?? -1;
        if (index < 0)
        {
            throw new KeyNotFoundException($"Skeleton has no bone named '{boneName}'.");
        }

        SetDelta(index, delta);
    }

    public void Rebuild()
    {
        if (_deltas.All(delta => delta.IsIdentity))
        {
            for (var index = 0; index < _skeleton.Bones.Count; index++)
            {
                var bone = _skeleton.Bones[index];
                _world[index] = bone.WorldBind;
                _skin[index] = Matrix4x4.Identity;
            }

            return;
        }

        var affected = new bool[_skeleton.Bones.Count];
        for (var index = 0; index < _skeleton.Bones.Count; index++)
        {
            var bone = _skeleton.Bones[index];
            var delta = _deltas[index];
            affected[index] = !delta.IsIdentity ||
                              (bone.ParentIndex >= 0 && affected[bone.ParentIndex]);
            if (!affected[index])
            {
                _world[index] = bone.WorldBind;
                _skin[index] = Matrix4x4.Identity;
                continue;
            }

            var channel = ComposeDelta(delta);

            if (bone.ParentIndex < 0)
            {
                _world[index] = channel * bone.LocalFromBind;
            }
            else
            {
                var parentWorld = _world[bone.ParentIndex];
                if ((bone.BoneFlags & 0x1C0) != 0)
                {
                    // Blender's INHERIT_SCALE_NONE (the mode used by the
                    // verified Python importer) has two parent transforms:
                    // rotation/scale ignores parent scale and shear, while
                    // location still uses the complete parent pose.  Using
                    // one scale-stripped matrix for both keeps child bones at
                    // bind length and badly distorts body proportions.
                    var rotationScaleBasis = bone.LocalFromBind * WithoutScale(parentWorld);
                    var locationBasis = bone.LocalFromBind * parentWorld;
                    var world = channel * rotationScaleBasis;
                    var location = Vector3.Transform(
                        new Vector3(channel.M41, channel.M42, channel.M43),
                        locationBasis);
                    world.M41 = location.X;
                    world.M42 = location.Y;
                    world.M43 = location.Z;
                    _world[index] = world;
                }
                else
                {
                    _world[index] = channel * bone.LocalFromBind * parentWorld;
                }
            }

            _skin[index] = bone.InverseBind * _world[index];
        }
    }

    /// <summary>
    /// World matrices of this pose with some bones' bind local transforms
    /// replaced (a motion frame), the deltas and scale inheritance applied on
    /// top exactly as <see cref="Rebuild"/> does. The pose itself is unchanged.
    /// </summary>
    public Matrix4x4[] WorldWithLocals(IReadOnlyDictionary<int, Matrix4x4> locals)
    {
        var world = new Matrix4x4[_skeleton.Bones.Count];
        for (var index = 0; index < world.Length; index++)
        {
            var bone = _skeleton.Bones[index];
            var local = locals.TryGetValue(index, out var replaced) ? replaced : bone.LocalFromBind;
            var channel = ComposeDelta(_deltas[index]);
            if (bone.ParentIndex < 0)
            {
                world[index] = channel * local;
            }
            else if ((bone.BoneFlags & 0x1C0) != 0)
            {
                var parentWorld = world[bone.ParentIndex];
                var posed = channel * local * WithoutScale(parentWorld);
                var location = Vector3.Transform(
                    new Vector3(channel.M41, channel.M42, channel.M43),
                    local * parentWorld);
                posed.M41 = location.X;
                posed.M42 = location.Y;
                posed.M43 = location.Z;
                world[index] = posed;
            }
            else
            {
                world[index] = channel * local * world[bone.ParentIndex];
            }
        }

        return world;
    }

    /// <summary>
    /// Replaces posed world matrices computed elsewhere (the settled cloth
    /// bones) and rebuilds the skin matrices of the bones that changed.
    /// </summary>
    public void ReplaceWorld(IReadOnlyList<Matrix4x4> world)
    {
        if (world.Count != _world.Length)
        {
            throw new ArgumentException("One world matrix per skeleton bone is required.", nameof(world));
        }

        for (var index = 0; index < _world.Length; index++)
        {
            if (world[index] == _world[index])
            {
                continue;
            }

            _world[index] = world[index];
            _skin[index] = _skeleton.Bones[index].InverseBind * world[index];
        }
    }

    private static Matrix4x4 ComposeDelta(in BoneDelta delta)
    {
        return Matrix4x4.CreateScale(delta.Scale) *
               Matrix4x4.CreateFromQuaternion(delta.Rotation) *
               Matrix4x4.CreateTranslation(delta.Position);
    }

    private static Matrix4x4 WithoutScale(in Matrix4x4 matrix)
    {
        var x = new Vector3(matrix.M11, matrix.M12, matrix.M13);
        var y = Vector3.Normalize(new Vector3(matrix.M21, matrix.M22, matrix.M23));
        var z = new Vector3(matrix.M31, matrix.M32, matrix.M33);

        // Nonuniform scale followed by a child rotation can shear the world basis.
        // Keep the bone's Y direction and split the roll correction equally
        // between the projected X and Z axes, as in Blender's NONE inheritance.
        x -= Vector3.Dot(x, y) * y;
        var xFromZ = Vector3.Cross(y, z);
        var orientation = Vector3.Dot(x, xFromZ);
        if (float.IsFinite(orientation) && orientation != 0f)
        {
            var sign = MathF.Sign(orientation);
            x = Vector3.Normalize(Vector3.Normalize(x) + sign * Vector3.Normalize(xFromZ));
            z = sign * Vector3.Cross(x, y);
            return new Matrix4x4(
                x.X, x.Y, x.Z, 0,
                y.X, y.Y, y.Z, 0,
                z.X, z.Y, z.Z, 0,
                matrix.M41, matrix.M42, matrix.M43, 1);
        }

        // A zero scale can collapse an axis. Preserve the TRS convention for
        // completing the missing axes when there is no full basis to align.
        if (Matrix4x4.Decompose(matrix, out _, out var rotation, out var translation) &&
            float.IsFinite(rotation.LengthSquared()))
        {
            return Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) *
                   Matrix4x4.CreateTranslation(translation);
        }

        throw new InvalidDataException("Could not remove inherited scale from a posed bone matrix.");
    }
}

public static class CpuSkinning
{
    public static Vector3 TransformPosition(
        Vector3 position,
        Vector4 weights,
        Byte4 paletteIndices,
        IReadOnlyList<int> palette,
        IReadOnlyList<Matrix4x4> skinMatrices)
    {
        var transformed = Vector3.Zero;
        Accumulate(paletteIndices.X, weights.X);
        Accumulate(paletteIndices.Y, weights.Y);
        Accumulate(paletteIndices.Z, weights.Z);
        Accumulate(paletteIndices.W, weights.W);
        return transformed;

        void Accumulate(byte paletteIndex, float weight)
        {
            if (weight == 0f)
            {
                return;
            }

            if (paletteIndex >= palette.Count)
            {
                throw new InvalidDataException($"Palette index {paletteIndex} exceeds palette size {palette.Count}.");
            }

            var boneIndex = palette[paletteIndex];
            if ((uint)boneIndex >= skinMatrices.Count)
            {
                throw new InvalidDataException($"Bone index {boneIndex} exceeds skeleton size {skinMatrices.Count}.");
            }

            transformed += Vector3.Transform(position, skinMatrices[boneIndex]) * weight;
        }
    }
}
