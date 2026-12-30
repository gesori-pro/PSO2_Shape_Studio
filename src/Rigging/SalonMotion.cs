using System.Numerics;
using AquaModelLibrary.Data.PSO2.Aqua;
using Pso2ShapeStudio.Character;

namespace Pso2ShapeStudio.Rigging;

// Face AQM and part FIG motions encode controls at fixed frame pairs, not a timeline to play.
public static class SalonMotion
{
    public static readonly (string Field, int Low, int High)[] FaceSliders =
    [
        ("", 0, 1),
        ("baseFIGR.noseHeightVerts.Z", 6, 8),
        ("baseFIGR.headVerts.X", 10, 12),
        ("baseFIGR.headVerts.Y", 14, 16),
        ("baseFIGR.headVerts.Z", 18, 20),
        ("baseFIGR.faceShapeVerts.X", 22, 24),
        ("baseFIGR.faceShapeVerts.Y", 26, 28),
        ("baseFIGR.faceShapeVerts.Z", 30, 32),
        ("baseFIGR.eyeShapeVerts.X", 34, 36),
        ("baseFIGR.eyeShapeVerts.Y", 38, 40),
        ("baseFIGR.eyeShapeVerts.Z", 42, 44),
        ("baseFIGR.eyeShapeVerts.Z", 2, 4),
        ("baseFIGR.noseHeightVerts.X", 46, 48),
        ("baseFIGR.noseHeightVerts.Y", 50, 52),
        ("baseFIGR.noseShapeVerts.X", 54, 56),
        ("baseFIGR.noseShapeVerts.Y", 58, 60),
        ("baseFIGR.noseShapeVerts.Z", 62, 64),
        ("baseFIGR.mouthVerts.X", 66, 68),
        ("baseFIGR.mouthVerts.Y", 70, 72),
        ("baseFIGR.mouthVerts.Z", 74, 76),
        ("eyeHorizontalPosition", 82, 84),
        ("@leftEyebrowVertical", 94, 96),
        ("@leftMouthVertical", 98, 100),
        ("@rightEyebrowVertical", 102, 104),
        ("@rightMouthVertical", 106, 108),
        ("@eyeCorner", 110, 112),
        ("@leftEyelidVertical", 114, 116),
        ("@leftEyebrowExpression", 118, 120),
        ("@rightEyelidVertical", 122, 124),
        ("@rightEyebrowExpression", 126, 128),
        ("@mouthA", 0, 130),
        ("@mouthI", 0, 132),
        ("@mouthU", 0, 134),
        ("@mouthE", 0, 136),
        ("@mouthO", 0, 138),
        ("@tongue", 0, 144),
        ("ngsSLID.mouthVertical", 146, 148),
        ("ngsSLID.eyebrowHoriz", 150, 152),
        ("ngsSLID.irisVertical", 154, 156),
        ("@tongueVertical", 158, 160),
        ("@tongueHorizontal", 162, 164),
        ("@mouthOpenClose", 117, 119),
        ("@mouthCornerPosition", 121, 123),
        ("@mouthCornerShape", 125, 127),
        ("@upperLipShape", 129, 131),
        ("@lowerLipShape", 133, 135),
        ("@upperLowerLipRatio", 137, 139),
        ("@teethOpenClose", 141, 143),
        ("@teethVerticalPosition", 145, 147),
        ("@lowerJawOpenClose", 149, 151),
        ("@eyelashAngle", 153, 155),
        ("@eyelashLength", 157, 159),
        ("@eyeShadows", 161, 163),
    ];

    public static Dictionary<string, Matrix4x4> Locals(byte[] bytes, SalonLook look, string part, float yaw = 0, int slot = 0)
    {
        var motion = new AquaMotion(bytes);
        var controls = new List<(int Frame, int Center, float Weight)>();
        if (part == "accessory")
        {
            var center = 2;
            foreach (var field in new[] { "posSliders", "rotSliders", "scaleSliders" })
            {
                var values = look.Values(field);
                for (var axis = 0; axis < 3; axis++, center += 4)
                {
                    var i = slot * 3 + axis;
                    if (i >= values.Length || values[i] == 0) continue;
                    controls.Add((center - Math.Sign(values[i]), center, Math.Min(1, Math.Abs(values[i]) / 127f)));
                }
            }
        }
        else
        {
            (string Field, int Low, int High)[] sliders = part switch
            {
                "face" => FaceSliders,
                "hair" => [("hairAdjust", 1, 3)],
                "ear" => [("ear_hornVerts.X", 1, 3), ("ear_hornVerts.Y", 5, 7), ("ear_hornVerts.Z", 9, 11)],
                "horn" => [("horns.X", 1, 3), ("horns.Y", 5, 7), ("horns.Z", 9, 11)],
                _ => []
            };
            foreach (var (field, low, high) in sliders)
            {
                var value = field.Length == 0 ? 127 : field.StartsWith('@')
                    ? look.ExpressionValue(field[1..]) : look.Get(field);
                if (value == 0 || (value < 0 && low == 0)) continue;
                controls.Add((value < 0 ? low : high, 0, Math.Min(1, Math.Abs((float)value) / 127f)));
            }
        }

        var result = new Dictionary<string, Matrix4x4>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in motion.motionKeys)
        {
            var name = node.mseg.nodeName.GetString().Trim();
            var position = Vector3.Zero;
            var scale = Vector3.One;
            var rotation = Quaternion.Identity;
            var changed = false;
            foreach (var key in node.keyData.Where(k => k.keyType is 1 or 2 or 3 && k.vector4Keys.Count > 0))
            {
                var frames = ShapeAdjustFile.DecodeFrames(key);
                var neutral = key.vector4Keys[0];
                if (key.keyType == 1) position = Xyz(neutral);
                if (key.keyType == 2) rotation = Quat(neutral);
                if (key.keyType == 3) scale = Xyz(neutral);
                if (frames.Length < 2) continue;
                foreach (var (frame, center, weight) in controls)
                {
                    // Legacy poses also key the odd frames when returning to rest.
                    if (part == "face" && !MatchesExpressionBone(frame, name)) continue;
                    var index = Array.IndexOf(frames, frame);
                    if (index < 0 || index >= key.vector4Keys.Count) continue;
                    var target = key.vector4Keys[index];
                    var mid = Array.IndexOf(frames, center);
                    var basis = mid >= 0 ? key.vector4Keys[mid] : neutral;
                    if (basis == target || (key.keyType == 2 && basis == -target)) continue;
                    changed = true;
                    if (key.keyType == 1) position += Xyz(target - basis) * weight;
                    if (key.keyType == 3)
                    {
                        var ratio = new Vector3(Ratio(target.X, basis.X), Ratio(target.Y, basis.Y), Ratio(target.Z, basis.Z));
                        scale *= Vector3.Lerp(Vector3.One, ratio, weight);
                    }
                    if (key.keyType == 2)
                    {
                        var inverse = Quaternion.Inverse(Quat(basis));
                        rotation = part == "accessory"
                            ? rotation * Quaternion.Slerp(Quaternion.Identity, inverse * Quat(target), weight)
                            : Quaternion.Slerp(Quaternion.Identity, Quat(target) * inverse, weight) * rotation;
                    }
                }
            }
            if (yaw != 0 && name is "eye_l_attach" or "eye_r_attach")
            {
                rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitX, name == "eye_l_attach" ? yaw : -yaw) * rotation;
                changed = true;
            }
            if (!changed) continue;
            var local = Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) *
                        Matrix4x4.CreateTranslation(position);
            if (part == "accessory")
            {
                var rest = Matrix4x4.Identity;
                foreach (var key in node.keyData.Where(k => k.vector4Keys.Count != 0))
                {
                    var value = key.vector4Keys[0];
                    rest = key.keyType switch
                    {
                        1 => rest * Matrix4x4.CreateTranslation(Xyz(value)),
                        2 => Matrix4x4.CreateFromQuaternion(Quat(value)) * rest,
                        3 => Matrix4x4.CreateScale(Xyz(value)) * rest,
                        _ => rest
                    };
                }
                if (!Matrix4x4.Invert(rest, out var inv)) continue;
                local *= inv;
            }
            result[name] = local;
        }
        return result;
    }

    private static bool MatchesExpressionBone(int frame, string name) => frame % 2 == 0 || (frame switch
    {
        >= 117 and <= 139 => name.StartsWith("lip_", StringComparison.Ordinal),
        >= 141 and <= 147 => name.StartsWith("mouthsizecontrol_", StringComparison.Ordinal) || name.StartsWith("lip_", StringComparison.Ordinal),
        149 or 151 => name.StartsWith("jaw", StringComparison.Ordinal) || name.StartsWith("faceline_", StringComparison.Ordinal),
        >= 153 and <= 163 => (frame <= 159 && name.StartsWith("eyelash_", StringComparison.Ordinal)) ||
                            (frame is not (157 or 159) && name is "eye_l_shadow" or "eye_r_shadow"),
        _ => true
    });

    private static Vector3 Xyz(Vector4 v) => new(v.X, v.Y, v.Z);
    private static Quaternion Quat(Vector4 v) => v.LengthSquared() < 1e-12f ? Quaternion.Identity :
        Quaternion.Normalize(new Quaternion(v.X, v.Y, v.Z, v.W));
    private static float Ratio(float a, float b) => MathF.Abs(b) < 1e-9f ? 1 : a / b;
}
