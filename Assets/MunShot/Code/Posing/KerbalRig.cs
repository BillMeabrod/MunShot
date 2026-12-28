using System.Collections.Generic;
using UnityEngine;

namespace MunShot.Posing
{
    /// <summary>Names on the game's kerbal rig.</summary>
    internal static class KerbalRig
    {
        /// <summary>Every bone of the kerbal skeleton is named bone_kerbal_* (bone_kerbal_head, …).</summary>
        public const string BonePrefix = "bone_kerbal_";

        // Bones, without the prefix
        public const string Head = "head";
        public const string Neck = "neck";

        /// <summary>The bone at the base of the neck: the neck and the helmet hang from it.</summary>
        public const string NeckBase = "neck_ach";

        public const string Helmet = "helmet";

        /// <summary>
        /// The bones each eye and its lids hang from. The game sizes and places these for each kerbal's own eyes (its
        /// eye height and symmetry); looking and blinking turn the bones under them.
        /// </summary>
        public const string LeftEyeSocket = "l_eye_offset";
        public const string RightEyeSocket = "r_eye_offset";

        /// <summary>The suit's hardware (air hose, chest box), skinned to the spine, pelvis and neck.</summary>
        public const string HoseMesh = "mesh_spacesuit_01_hardware";

        /// <summary>
        /// The eyes' meshes start with this, and the eyeballs among them have <see cref="EyeballPart"/> in their name
        /// ("mesh_eye_m_ball_l_original").
        /// </summary>
        public const string EyeMeshPrefix = "mesh_eye_";
        public const string EyeballPart = "_ball_";

        /// <summary>The hair's meshes start with this ("hairstyle_m_01"), coloured by <see cref="HairColorProperty"/>.</summary>
        public const string HairMeshPrefix = "hairstyle_";

        /// <summary>The hair's colour on its material or renderer (KSP2/KerbalHair2's _RandomColor).</summary>
        public const string HairColorProperty = "_RandomColor";

        // The thumbs' rest rotations: the base as in body_spacesuit_01.prefab (local euler angles, from
        // Tools/RigDiscovery/out/body_spacesuit_01.prefab.axes.txt), beside the open hand; the outer joints bent 10°
        // each, where the prefab has them bent about 25° (a hook once the thumb is spread out) and straight looks too
        // long
        private static readonly Dictionary<string, Vector3> RestEulers = new Dictionary<string, Vector3>
            {
                ["l_thumb_01"] = new Vector3(3.34f, 50.18f, 15.06f),
                ["l_thumb_02"] = new Vector3(0f, 350f, 0f),
                ["l_thumb_03"] = new Vector3(0f, 350f, 0f),
                ["r_thumb_01"] = new Vector3(356.66f, 309.82f, 15.06f),
                ["r_thumb_02"] = new Vector3(0f, 10f, 0f),
                ["r_thumb_03"] = new Vector3(0f, 10f, 0f),
            };

        /// <summary>A bone's rest rotation (relative to its parent), for the bones that have one listed.</summary>
        public static bool TryGetRest(string bone, out Quaternion rest)
        {
            bool known = RestEulers.TryGetValue(bone, out Vector3 euler);
            rest = known ? Quaternion.Euler(euler) : Quaternion.identity;
            return known;
        }
    }
}
