using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Experimental.Animations;
using UnityEngine.Playables;

namespace MunShot.Posing
{
    /// <summary>
    /// Holds one Animator in a pose: a <see cref="ClipPose"/>, a <see cref="BonePose"/>, or both, and gives the
    /// Animator back when released.
    ///
    /// A clip plays through a Playables graph of its own, paused at the pose's time. The game's own animation keeps
    /// running underneath; this graph's output is sorted after it, so the held frame is what's shown for every bone the
    /// clip animates. Bones it doesn't animate keep the game's animation, unless <see cref="FreezeBaseAnimation"/> is
    /// on. The graph runs on unscaled time, so the pose holds while the game is paused or time is frozen.
    /// The kerbal's own eye size and height are kept whatever the clip: most clips have everyone's eyes alike.
    ///
    /// A bone pose is set after all of that, every frame (<see cref="BonePoseDriver"/>), so its bones show exactly as
    /// given, over the clip and the game's animation alike.
    /// </summary>
    public sealed class PosePlayer
    {
        // Sorted after the Animator's own controller output (which uses the default order), so ours is applied last
        private const ushort OutputSortingOrder = 1000;

        // See ApplyGameAnimation: three steps are needed
        private const int SettleSteps = 3;
        private const float SettleStepSeconds = 0.0001f;

        private readonly Action<string> _logError;
        private readonly Action<string> _logInfo;
        private readonly Func<Animator, float> _gameSpeedFor;

        private PlayableGraph _graph;
        private AnimationClipPlayable _clipPlayable;
        private AnimationClip _clip;
        private Animator _animator;
        private BonePoseDriver _driver;
        private PoseEdits.BoneEdits _edits;

        // The kerbal's bones by name (without the prefix) and its air hose, kept between a slider's steps, as one being
        // dragged updates the driver on every step
        private Animator _rigOf;
        private readonly Dictionary<string, Transform> _bonesByName = new Dictionary<string, Transform>(StringComparer.Ordinal);
        private SkinnedMeshRenderer _hose;

        // The kerbal's own eye sockets, read before a clip is laid over them; empty when no clip is held
        private readonly List<(Transform bone, Vector3 position, Vector3 scale)> _sockets = new List<(Transform, Vector3, Vector3)>();

        private EyeOverlay _eyes;
        private EyeLashes _lashes;
        private bool _baseFrozen;

        /// <summary>The clip pose being held, or null when no clip is held.</summary>
        public ClipPose? Current { get; private set; }

        /// <summary>The bone pose being held, or null when none is.</summary>
        public BonePose CurrentBones { get; private set; }

        /// <summary>Whether the player's slider edits (<see cref="PoseEdits"/>) are laid over the pose.</summary>
        public bool HasEdits => _edits != null;

        /// <summary>The eye look shown, or null when the kerbal's own eyes show.</summary>
        public EyeStyle CurrentEyes { get; private set; }

        /// <summary>Whether the kerbal has been given eyelashes (<see cref="EyeLashes"/>).</summary>
        public bool CurrentLashes { get; private set; }

        /// <summary>
        /// Whether a pose is held and its Animator still exists (the kerbal can be destroyed while posed, e.g. on
        /// a scene change or when the EVA ends).
        /// </summary>
        public bool IsHolding => _animator != null && ((Current.HasValue && _graph.IsValid()) || CurrentBones != null);

        /// <summary>
        /// Whether the game's own animation is paused while a pose is held. The held clip only covers the bones it
        /// animates; everything else keeps playing the game's animation unless this is on.
        /// </summary>
        public bool FreezeBaseAnimation { get; private set; }

        /// <param name="logError">Where failures are reported.</param>
        /// <param name="logInfo">Where what was done is reported (e.g. how an eye look was fitted).</param>
        /// <param name="gameSpeedFor">
        /// The speed the game would give an Animator right now, used to hand it back after freezing it. The game
        /// only sets the speed when the time-warp rate changes, so restoring a remembered value could leave a stale
        /// speed if warp changed while frozen.
        /// </param>
        public PosePlayer(Action<string> logError, Action<string> logInfo, Func<Animator, float> gameSpeedFor)
        {
            _logError = logError ?? throw new ArgumentNullException(nameof(logError));
            _logInfo = logInfo ?? throw new ArgumentNullException(nameof(logInfo));
            _gameSpeedFor = gameSpeedFor ?? throw new ArgumentNullException(nameof(gameSpeedFor));
        }

        /// <summary>
        /// The Animator's clips by name, one entry per name (the controller lists a clip once per state using it).
        /// </summary>
        public static IReadOnlyList<AnimationClip> GetClips(Animator animator)
        {
            var clips = new List<AnimationClip>();
            RuntimeAnimatorController controller = animator != null ? animator.runtimeAnimatorController : null;
            if (controller == null) return clips;

            var seen = new HashSet<string>();
            foreach (AnimationClip clip in controller.animationClips)
                if (clip != null && seen.Add(clip.name))
                    clips.Add(clip);
            clips.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return clips;
        }

        /// <summary>Holds <paramref name="animator"/> in a clip pose, with no bones posed over it.</summary>
        public bool Hold(Animator animator, ClipPose pose) => Hold(animator, pose, null);

        /// <summary>
        /// Holds <paramref name="animator"/> in <paramref name="clip"/> (or the game's own animation, if null) with
        /// <paramref name="bones"/> (if any) set over it, <paramref name="eyes"/> (if any) laid over its eyes, and
        /// eyelashes if <paramref name="lashes"/>.
        /// Holding the same Animator in another pose swaps the clip if it changed and moves the held frame; a
        /// different Animator releases the previous one first.
        /// </summary>
        /// <returns>
        /// False, with the reason logged, when there's nothing to hold or the Animator has no clip of that name. Bones
        /// the kerbal doesn't have are logged and skipped; the rest of the pose still holds.
        /// </returns>
        public bool Hold(Animator animator, ClipPose? clip, BonePose bones, EyeStyle eyes = null, bool lashes = false)
        {
            string what = clip.HasValue ? (bones != null ? $"{clip.Value} with {bones}" : clip.Value.ToString()) : bones?.ToString();
            if (animator == null)
            {
                _logError($"Cannot hold {what ?? "a pose"}: no Animator was given.");
                return false;
            }
            if (what == null)
            {
                _logError($"Cannot hold a pose on '{animator.name}': it has neither a clip nor bones.");
                return false;
            }

            AnimationClip found = null;
            if (clip.HasValue)
            {
                found = FindClip(animator, clip.Value.ClipName);
                if (found == null)
                {
                    RuntimeAnimatorController controller = animator.runtimeAnimatorController;
                    _logError($"Cannot hold {what} on '{animator.name}': its controller "
                              + $"'{(controller != null ? controller.name : "<none>")}' has no clip named '{clip.Value.ClipName}'.");
                    return false;
                }
            }

            if (_animator != animator) Release();
            _animator = animator;

            if (found != null)
            {
                if (!_graph.IsValid())
                {
                    ReadSockets();
                    Build(animator);
                }
                if (_clip != found) SetClip(found);
                // Held past the end means held on the last frame, as the pose lab's slider allows the full length
                float time = Mathf.Min(clip.Value.Time, found.length);
                _clipPlayable.SetTime(time);
                Current = new ClipPose(found.name, time);
            }
            else
            {
                ReleaseClip();
            }

            SetBones(bones);
            SetEyes(eyes);
            SetLashes(lashes);
            ApplyBaseFreeze();
            return true;
        }

        /// <summary>Gives the Animator back to the game's own animation. Safe to call when nothing is held.</summary>
        public void Release()
        {
            UnfreezeBase();
            ReleaseClip();
            _edits = null;
            SetBones(null);
            SetEyes(null);
            SetLashes(false);
            _animator = null;
            _rigOf = null;
            _bonesByName.Clear();
            _hose = null;
        }

        /// <summary>
        /// Lays the player's slider edits (<see cref="PoseEdits.ToBones"/>) over whatever <paramref name="animator"/>
        /// shows (a held pose or its own animation), until changed, cleared with null, or <see cref="Release"/>d.
        /// Holding another pose on the same Animator keeps them; a different Animator releases this one first.
        /// </summary>
        public void SetEdits(Animator animator, PoseEdits.BoneEdits edits)
        {
            if (animator == null) return;
            bool sameAnimator = _animator == animator;
            if (!sameAnimator) Release();
            _animator = animator;
            _edits = edits != null && edits.Turns.Count + edits.Slides.Count > 0 ? edits : null;
            // A slider being dragged changes only the edits: the pose's bones stay as the driver has them
            UpdateDriver(poseChanged: !sameAnimator);
        }

        /// <summary>Turns <see cref="FreezeBaseAnimation"/> on or off, taking effect at once if a pose is held.</summary>
        public void SetFreezeBaseAnimation(bool freeze)
        {
            FreezeBaseAnimation = freeze;
            ApplyBaseFreeze();
        }

        /// <summary>
        /// Called every frame: keeps the game's animation paused while frozen, since the game sets the Animator's
        /// speed again whenever the time-warp rate changes.
        /// </summary>
        public void Tick() => ApplyBaseFreeze();

        /// <summary>
        /// Moves the held clip to <paramref name="time"/> and applies it to the bones immediately, within this frame,
        /// without changing <see cref="Current"/>. For sampling what a clip moves; follow with <see cref="Hold"/> to
        /// go back to the held frame.
        /// </summary>
        public bool ApplyNow(float time)
        {
            if (!IsHolding || !Current.HasValue || !_graph.IsValid()) return false;
            _clipPlayable.SetTime(Mathf.Clamp(time, 0f, _clip.length));
            _graph.Evaluate(0f);
            return true;
        }

        /// <summary>
        /// Applies the game's own animation to <paramref name="animator"/>'s bones at once, with its parameters as they
        /// are now, even off screen, frozen or with the game paused. Not while a pose is held.
        /// </summary>
        internal static void ApplyGameAnimation(Animator animator)
        {
            AnimatorCullingMode culling = animator.cullingMode;
            float speed = animator.speed;
            animator.cullingMode = AnimatorCullingMode.AlwaysAnimate;
            animator.speed = 1f;
            // The eyes follow their parameters an update late, and on an Animator just built only once some time has
            // passed: a few steps too short to see
            for (int i = 0; i < SettleSteps; i++) animator.Update(SettleStepSeconds);
            animator.speed = speed;
            animator.cullingMode = culling;
        }

        private void Build(Animator animator)
        {
            _graph = PlayableGraph.Create($"MunShot Pose ({animator.name})");
            _graph.SetTimeUpdateMode(DirectorUpdateMode.UnscaledGameTime);
            var output = AnimationPlayableOutput.Create(_graph, "MunShot Pose", animator);
            output.SetSortingOrder(OutputSortingOrder);
            _graph.Play();
        }

        private void ReleaseClip()
        {
            if (_graph.IsValid()) _graph.Destroy();
            _graph = default;
            _clipPlayable = default;
            _clip = null;
            Current = null;
            _sockets.Clear();
        }

        // Remembers the eye sockets as the game's own animation has them, which is where a kerbal's own eye height and
        // symmetry show. The animation is applied first, as the bones may still hold something else (a clip just
        // released, or one sampled for the jetpack)
        private void ReadSockets()
        {
            ApplyGameAnimation(_animator);
            FindRig(again: false);
            _sockets.Clear();
            foreach (string name in new[] { KerbalRig.LeftEyeSocket, KerbalRig.RightEyeSocket })
            {
                if (_bonesByName.TryGetValue(name, out Transform socket))
                    _sockets.Add((socket, socket.localPosition, socket.localScale));
                else
                    _logError($"Pose on '{_animator.name}': no bone '{KerbalRig.BonePrefix + name}'; that eye takes the clip's size and height.");
            }
        }

        // Holds the pose's bones (null for none) and hands them to the driver
        private void SetBones(BonePose bones)
        {
            CurrentBones = bones;
            UpdateDriver();
        }

        // Finds the edits' bones on the kerbal, and the pose's too unless only the edits changed, and hands them to the
        // driver, with the kerbal's own eye sockets; with none of these, the driver goes
        private void UpdateDriver(bool poseChanged = true)
        {
            BonePose bones = CurrentBones;
            if ((bones == null && _edits == null && _sockets.Count == 0) || _animator == null)
            {
                // Switched off at once: Destroy waits for the end of the frame, and a driver added again before then
                // mustn't find this one
                if (_driver != null)
                {
                    _driver.enabled = false;
                    UnityEngine.Object.Destroy(_driver);
                }
                _driver = null;
                return;
            }

            // Looked for afresh with every new pose (the game can add to a kerbal after it's built), but not on every
            // step of a slider
            FindRig(again: poseChanged);
            Dictionary<string, Transform> byName = _bonesByName;

            var missing = new List<string>();
            List<(Transform, T)> Find<T>(IReadOnlyDictionary<string, T> list)
            {
                var found = new List<(Transform, T)>();
                if (list == null) return found;
                foreach (KeyValuePair<string, T> bone in list)
                {
                    if (byName.TryGetValue(bone.Key, out Transform t)) found.Add((t, bone.Value));
                    else missing.Add(bone.Key);
                }
                return found;
            }
            bool newDriver = _driver == null;
            if (newDriver)
            {
                BonePoseDriver existing = _animator.GetComponent<BonePoseDriver>();
                _driver = existing != null && existing.enabled ? existing : _animator.gameObject.AddComponent<BonePoseDriver>();
            }
            if (poseChanged || newDriver)
            {
                List<(Transform, Quaternion)> set = Find(bones?.Rotations), turned = Find(bones?.Turns);
                List<(Transform, Vector3)> moved = Find(bones?.Moves), placed = Find(bones?.Positions);
                _driver.Set(set, turned, moved, placed);
                _driver.SetSockets(_sockets);
            }

            var edits = new List<(Transform, Quaternion, Quaternion)>();
            foreach ((Transform bone, (Quaternion parent, Quaternion own) turns) in Find(_edits?.Turns))
                edits.Add((bone, turns.parent, turns.own));
            List<(Transform, Vector3)> slides = Find(_edits?.Slides);
            var rests = new List<(Transform, Quaternion)>();
            if (_edits != null)
                foreach (string bone in _edits.FromRest)
                    if (byName.TryGetValue(bone, out Transform t) && KerbalRig.TryGetRest(bone, out Quaternion rest))
                        rests.Add((t, rest));
            if (missing.Count > 0)
                _logError($"Pose on '{_animator.name}': no bones named {string.Join(", ", missing)} (without the "
                          + $"'{KerbalRig.BonePrefix}' prefix); those parts keep their animation.");

            _driver.SetEdits(edits, slides, rests);

            // With edits: the helmet goes with the head (even unturned, so resetting the head brings both back in the
            // same frame), and the air hose stays as the pose has it
            var followers = new List<(Transform, Transform)>();
            if (_edits != null
                && byName.TryGetValue(KerbalRig.Helmet, out Transform helmet)
                && byName.TryGetValue(KerbalRig.Head, out Transform head))
                followers.Add((helmet, head));
            _driver.SetFollowers(followers);
            byName.TryGetValue(KerbalRig.NeckBase, out Transform neckBase);
            byName.TryGetValue(KerbalRig.Neck, out Transform neck);
            _driver.KeepUnedited(_edits != null ? _hose : null, neckBase, neck);
        }

        // Finds the kerbal's bones and air hose, if it hasn't for this Animator yet or is told to again
        private void FindRig(bool again)
        {
            if (!again && _rigOf != null && _rigOf == _animator) return;
            _rigOf = _animator;
            _bonesByName.Clear();
            _hose = null;
            foreach (Transform t in _animator.GetComponentsInChildren<Transform>(true))
                if (t.name.StartsWith(KerbalRig.BonePrefix, StringComparison.Ordinal))
                    _bonesByName[t.name.Substring(KerbalRig.BonePrefix.Length)] = t;
            foreach (SkinnedMeshRenderer mesh in _animator.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (mesh.name == KerbalRig.HoseMesh) _hose = mesh;
        }

        // Gives the kerbal eyelashes, or its own lids back
        private void SetLashes(bool lashes)
        {
            if (lashes == CurrentLashes && (_lashes != null) == lashes) return;
            _lashes?.Release();
            _lashes = null;
            CurrentLashes = lashes;
            if (lashes && _animator != null) _lashes = EyeLashes.Apply(_animator.transform, _logInfo, _logError);
        }

        // Shows the eye look over the kerbal's eyes, in place of any shown before; null takes it away
        private void SetEyes(EyeStyle eyes)
        {
            _eyes?.Destroy();
            _eyes = null;
            CurrentEyes = eyes;
            if (eyes != null && _animator != null) _eyes = EyeOverlay.Create(_animator.transform, eyes, _logInfo, _logError);
        }

        private void SetClip(AnimationClip clip)
        {
            if (_clipPlayable.IsValid()) _clipPlayable.Destroy();

            _clipPlayable = AnimationClipPlayable.Create(_graph, clip);
            _clipPlayable.SetApplyFootIK(false);
            // The graph is already playing, which new playables follow: pause this one so only we move its time
            _clipPlayable.Pause();
            _clipPlayable.SetSpeed(0d);
            _graph.GetOutput(0).SetSourcePlayable(_clipPlayable);
            _clip = clip;
        }

        private static AnimationClip FindClip(Animator animator, string clipName)
        {
            RuntimeAnimatorController controller = animator.runtimeAnimatorController;
            if (controller == null) return null;
            foreach (AnimationClip clip in controller.animationClips)
                if (clip != null && clip.name == clipName)
                    return clip;
            return null;
        }

        private void ApplyBaseFreeze()
        {
            if (FreezeBaseAnimation && IsHolding)
            {
                _animator.speed = 0f;
                _baseFrozen = true;
            }
            else
            {
                UnfreezeBase();
            }
        }

        private void UnfreezeBase()
        {
            if (!_baseFrozen) return;
            _baseFrozen = false;
            if (_animator != null) _animator.speed = _gameSpeedFor(_animator);
        }
    }
}
