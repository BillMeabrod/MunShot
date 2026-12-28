using System;
using System.Collections.Generic;
using KSP.Game;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MunShot.Posing
{
    /// <summary>
    /// A visual-only copy of a kerbal for photo mode: the game's own kerbal model, built from the kerbal's roster
    /// record (so the original needn't be in the scene), with the EVA animation controller so stock poses can be held on it. It has no physics and no part in
    /// the simulation. Made by <see cref="PhotoDoubleFactory"/>; the game builds the body, head and helmet over a few
    /// frames, and <see cref="Tick"/> finishes the double once it has.
    /// </summary>
    public sealed class PhotoDouble
    {
        public enum BuildState
        {
            Building,
            Ready,
            Failed
        }

        // The game builds a kerbal over several frames (it loads the parts first); give up after this
        private const float BuildTimeoutSeconds = 20f;

        // The game rebinds the Animator on its first update after the kerbal is built, which resets parameters:
        // finish (and set the face) only after that
        private const int FramesAfterBuilt = 2;

        // The helmet's glass is "mesh_helmet_01_visor" on the kerbal rig
        private const string VisorName = "visor";

        // Where Redux puts an EVA kerbal's helmet lights, and the helmet mesh whose lamps glow with them
        // (Module_Kerbal.TryInitEvaLightVfx), and how bright the glow is when they're on (its evaEmissiveColor)
        private const string HelmetName = "helm_spacesuit_01(Clone)";
        private const string HelmetMeshName = "mesh_helmet_01";
        private static readonly int EmissionMapId = Shader.PropertyToID("_EmissionMap");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");
        private static readonly Color LampGlow = new Color(2.6082377f, 2.6082377f, 2.6082377f, 1f);

        // The game's animation names for a kerbal's own eye height and eye symmetry, and the attributes they come from
        private const string EyeOffsetParameter = "eyeOffsetPercentage";
        private const string EyeSymmetryParameter = "EyeSymmetry_Phase";
        private const string EyeHeightAttribute = "EYEHEIGHT";
        private const string EyeSymmetryAttribute = "EYESYMMETRY";

        private readonly float _startedAt;
        private int _framesSinceBuilt;

        // The helmet lights, once fitted, and the helmet's own material copy whose lamps glow
        private Light[] _lights;
        private Material _helmetMaterial;
        private bool _lightsRequested;

        public KerbalCandidate Source { get; }
        public Kerbal3DModel Model { get; }
        public Animator Animator { get; }
        public BuildState State { get; private set; } = BuildState.Building;

        /// <summary>Why the double failed, when <see cref="State"/> is <see cref="BuildState.Failed"/>.</summary>
        public string Failure { get; private set; }

        internal PhotoDouble(KerbalCandidate source, Kerbal3DModel model, Animator animator)
        {
            Source = source;
            Model = model;
            Animator = animator;
            _startedAt = Time.unscaledTime;
        }

        /// <summary>Called every frame while building; returns true on the frame the double becomes ready or fails.</summary>
        public bool Tick()
        {
            if (State != BuildState.Building) return false;

            if (Model == null)
                return Fail("its model was destroyed while being built");

            if (!Model.CharacterExists)
            {
                if (Time.unscaledTime - _startedAt > BuildTimeoutSeconds)
                    return Fail($"the game didn't finish building it within {BuildTimeoutSeconds:0} seconds");
                return false;
            }

            if (++_framesSinceBuilt < FramesAfterBuilt) return false;

            SetFace();
            State = BuildState.Ready;
            return true;
        }

        /// <summary>Whether the helmet is on (it is when a double is built, as for any kerbal outside).</summary>
        public bool HelmetOn { get; private set; } = true;

        /// <summary>Whether the visor glass is shown on the helmet.</summary>
        public bool VisorOn { get; private set; } = true;

        /// <summary>
        /// Puts the helmet on or takes it off, the game's own way (<see cref="Kerbal3DModel.SetHelmetVisible"/>, as
        /// the IVA helmet toggle does): the helmet, its visor and the neck ring all go together.
        /// </summary>
        public void SetHelmet(bool on)
        {
            HelmetOn = on;
            if (Model != null) Model.SetHelmetVisible(on);
            ApplyLights();
        }

        /// <summary>Whether the helmet lights are switched on (off when a double is built). They only shine with the helmet on.</summary>
        public bool LightsOn { get; private set; }

        /// <summary>
        /// Switches the helmet lights on or off, Redux's way for an EVA kerbal: its light rig on the helmet, and the
        /// helmet's lamps glowing, shown only while the helmet is on. The lights are fitted the first time they go on
        /// (<paramref name="assets"/> may have to load them first); <paramref name="logWarning"/> hears if they can't be.
        /// </summary>
        public void SetLights(bool on, HelmetLightAssets assets, Action<string> logWarning)
        {
            LightsOn = on;
            if (on && !_lightsRequested)
            {
                _lightsRequested = true;
                assets.Get((rig, glow) => FitLights(rig, glow, logWarning));
            }
            ApplyLights();
        }

        // As Redux does: the rig under the helmet, and the glow texture on the helmet's material
        private void FitLights(GameObject rig, Texture2D glow, Action<string> logWarning)
        {
            if (Model == null || rig == null) return;
            Transform helmet = FindChild(Model.transform, HelmetName);
            if (helmet == null)
            {
                logWarning($"Photo double of {Source.Name}: no helmet '{HelmetName}' to fit helmet lights to.");
                return;
            }
            Transform mesh = helmet.Find(HelmetMeshName);
            var renderer = mesh != null ? mesh.GetComponent<MeshRenderer>() : null;
            if (renderer != null && glow != null)
            {
                _helmetMaterial = renderer.material;
                _helmetMaterial.SetTexture(EmissionMapId, glow);
            }
            GameObject lights = Object.Instantiate(rig, helmet, false);
            _lights = lights.GetComponentsInChildren<Light>(true);
            // Never the handles, which are for placing, not part of the scene
            foreach (Light light in _lights) light.cullingMask &= ~(1 << HandlesCamera.Layer);
            ApplyLights();
        }

        private void ApplyLights()
        {
            bool shining = LightsOn && HelmetOn;
            if (_helmetMaterial != null) _helmetMaterial.SetColor(EmissionColorId, shining ? LampGlow : Color.black);
            if (_lights == null) return;
            foreach (Light light in _lights)
                if (light != null) light.enabled = shining;
        }

        private static Transform FindChild(Transform parent, string name)
        {
            foreach (Transform child in parent)
            {
                if (child.name == name) return child;
                Transform found = FindChild(child, name);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>
        /// Shows or hides the visor glass, so the face can be seen without reflections. The game has no visor switch,
        /// so the visor's renderers are hidden the way originals are (forceRenderingOff); the helmet stays on.
        /// </summary>
        public void SetVisor(bool on)
        {
            VisorOn = on;
            if (Model == null) return;
            int found = 0;
            foreach (Renderer renderer in Model.GetComponentsInChildren<Renderer>(true))
            {
                if (renderer.gameObject.name.IndexOf(VisorName, StringComparison.OrdinalIgnoreCase) < 0) continue;
                renderer.forceRenderingOff = !on;
                found++;
            }
            if (found == 0) VisorWarning = $"Photo double of {Source.Name}: no visor found (no renderer named '*{VisorName}*').";
        }

        /// <summary>Set when <see cref="SetVisor"/> found no visor to show or hide.</summary>
        public string VisorWarning { get; private set; }

        /// <summary>Removes the double from the scene and from the game's update list.</summary>
        public void Destroy()
        {
            if (Model != null)
            {
                GameManager.Instance?.Game?.UnregisterUpdate(Model);
                Object.Destroy(Model.gameObject);
            }
            // The helmet's material copy made for the glow isn't the model's to destroy
            if (_helmetMaterial != null) Object.Destroy(_helmetMaterial);
            _helmetMaterial = null;
            _lights = null;
        }

        /// <summary>Set when the face couldn't be set up fully: the double still works, it may just look a little off.</summary>
        public string FaceWarning { get; private set; }

        // Gives the double this kerbal's own face, the way the game does for every kerbal in flight
        // (AnimationManager.InitAttributeValues): eye height and eye symmetry from the kerbal's attributes
        private void SetFace()
        {
            var problems = new List<string>();
            SetFloatFromAttribute(EyeOffsetParameter, EyeHeightAttribute, value => Convert.ToInt32(value), problems);
            SetFloatFromAttribute(EyeSymmetryParameter, EyeSymmetryAttribute, value => Convert.ToSingle(value), problems);
            // The game may be paused, when the Animator wouldn't get to the eyes by itself
            if (Animator != null) PosePlayer.ApplyGameAnimation(Animator);
            if (problems.Count > 0) FaceWarning = $"Photo double of {Source.Name}: face not fully set up ({string.Join("; ", problems)}).";
        }

        private void SetFloatFromAttribute(string parameter, string attribute, Func<object, float> convert,
                                           List<string> problems)
        {
            if (!HasFloatParameter(parameter))
            {
                problems.Add($"the animation controller has no '{parameter}'");
                return;
            }
            if (Model.Attributes == null || !Model.Attributes.TryGetValue(attribute, out object value) || value == null)
            {
                problems.Add($"the kerbal has no '{attribute}' attribute");
                return;
            }
            try
            {
                Animator.SetFloat(parameter, convert(value));
            }
            catch (Exception e) when (e is FormatException || e is InvalidCastException || e is OverflowException)
            {
                problems.Add($"'{attribute}' is {value.GetType().Name} '{value}', not a number");
            }
        }

        private bool HasFloatParameter(string name)
        {
            if (Animator == null) return false;
            foreach (AnimatorControllerParameter parameter in Animator.parameters)
                if (parameter.type == AnimatorControllerParameterType.Float && parameter.name == name)
                    return true;
            return false;
        }

        private bool Fail(string reason)
        {
            State = BuildState.Failed;
            Failure = $"Photo double of {Source.Name} failed: {reason}.";
            return true;
        }
    }
}
