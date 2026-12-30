using System.Numerics;
using Pso2ShapeStudio.Formats;

namespace Pso2ShapeStudio.Rigging;

// Keep salon parts out of the outfit's AQN and saved AQM. Each part has a private
// palette range, even when two accessory slots use the same model.
public sealed record SalonRig(
    string Part, AqnSkeleton Skeleton, IReadOnlyDictionary<string, Matrix4x4> Locals,
    (string Bone, string Node)[] Attachments, int AttachPoint)
{
    private static readonly string[] Targets =
    [
        "", "headtop_efhd", "eyesroot", "nosebridge", "mouthattach", "mouthattach2", "rear_2", "lear_2",
        "head2", "neck", "neck0", "r_breast_top", "c_breast_top", "l_breast_top", "spine1_efce", "spine2",
        "hip", "crotch", "l_clavicle", "l_upperarm", "l_upperarm_tw", "l_forearm", "l_forearm_tw", "l_hand",
        "r_clavicle", "r_upperarm", "r_upperarm_tw", "r_forearm", "r_forearm_tw", "r_hand",
        "l_thigh", "l_thigh_tw", "l_knee", "l_foot_effl", "r_thigh", "r_thigh_tw", "r_knee", "r_foot_effr",
        ..from side in new[] { "l", "r" } from digit in Enumerable.Range(0, 5)
          from joint in Enumerable.Range(1, digit == 0 ? 2 : 3) select $"{side}_finger_{digit}{joint}"
    ];

    public static IReadOnlyList<Matrix4x4> Pose(AqnSkeleton body, SkeletonPose pose, IReadOnlyList<SalonRig> parts)
    {
        if (parts.Count == 0) return pose.SkinMatrices;
        var skin = new List<Matrix4x4>(body.Bones.Count + parts.Sum(p => p.Skeleton.Bones.Count));
        skin.AddRange(pose.SkinMatrices);
        var anchors = new Dictionary<string, (SkeletonBone Bone, Matrix4x4 World)>(StringComparer.OrdinalIgnoreCase);
        foreach (var bone in body.Bones)
            anchors.TryAdd(bone.Name, (bone, pose.WorldMatrices[bone.Index]));

        foreach (var part in parts)
        {
            var accessory = part.Part == "accessory";
            var world = new Matrix4x4[part.Skeleton.Bones.Count];
            var followAll = part.Attachments.Any(pair => pair.Bone == "all");
            var movedTo = part.AttachPoint > 0 && part.AttachPoint < Targets.Length ? Targets[part.AttachPoint] : "";
            foreach (var bone in part.Skeleton.Bones)
            {
                var name = bone.Name.Trim();
                var local = part.Locals.GetValueOrDefault(name, bone.LocalFromBind);
                var parent = bone.ParentIndex;
                var matrix = (accessory ? bone.LocalFromBind : local) *
                             (parent < 0 ? Matrix4x4.Identity : world[parent]);
                if (accessory)
                {
                    var index = Array.FindIndex(part.Attachments, pair =>
                        pair.Node.Equals(name, StringComparison.OrdinalIgnoreCase) || (pair.Node == "root" && parent < 0));
                    var source = followAll ? name : index >= 0 ? part.Attachments[index].Bone : "";
                    var target = !followAll && movedTo.Length > 0 && (index == 0 || parent < 0) ? movedTo : source;
                    if (anchors.TryGetValue(target, out var anchor))
                    {
                        var offset = anchors.TryGetValue(source, out var original)
                            ? bone.WorldBind * original.Bone.InverseBind : Matrix4x4.Identity;
                        matrix = offset * anchor.World;
                    }
                    if (part.Locals.TryGetValue(name, out var delta)) matrix = delta * matrix;
                }
                else
                {
                    var stem = name.TrimEnd('0','1','2','3','4','5','6','7','8','9');
                    if (parent < 0 && anchors.TryGetValue("neck", out var neck))
                        matrix = bone.WorldBind * neck.Bone.InverseBind * neck.World;
                    else if (parent >= 0 && stem == "head" && anchors.TryGetValue("head", out var head))
                        matrix = local * part.Skeleton.Bones[parent].WorldBind * head.Bone.InverseBind * head.World;
                    else if (part.Part == "teeth" && anchors.TryGetValue(stem, out var mouth))
                        matrix = mouth.World;
                    if (part.Part == "face") anchors.TryAdd(name, (bone, matrix));
                }
                world[bone.Index] = matrix;
                skin.Add(bone.InverseBind * matrix);
            }
        }
        return skin;
    }
}
