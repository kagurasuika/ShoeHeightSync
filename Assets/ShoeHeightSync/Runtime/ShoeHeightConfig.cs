using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using VRC.SDKBase;

namespace ShoeHeightSync
{
    /// <summary>
    /// Settings only. Nothing on the avatar is changed in the scene: the NDMF pass reads this on the build copy,
    /// generates everything there, and removes this component.
    /// </summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    public sealed class ShoeHeightConfig : MonoBehaviour, IEditorOnly
    {
        /// <summary>Raise: the whole avatar stands higher and the viewpoint goes up with it. Scale: the skeleton shrinks, the viewpoint stays.</summary>
        public enum Method { Raise, Scale }

        [Serializable]
        public sealed class Shoe
        {
            public Renderer mesh;
            [Tooltip("可空。鞋子不是靠物体开关、而是靠材质/形态键/Renderer 隐藏时，指定一个随它开关的物体。")]
            public GameObject trigger;
            public bool use = true;
            public bool manual;
            [HideInInspector] public bool addedByHand; // Explicit mesh choice, independent of manual height.
            [Tooltip("鞋底低于地面（模型原点）多少毫米")] public float manualMm;
            public float trimMm;
            public float measuredMm;

            /// <summary>The object whose visibility means "this shoe is worn", or null when the shoe is gone.</summary>
            public GameObject Trigger => !mesh ? null : trigger ? trigger : mesh.gameObject;
            public bool IsOn(Transform avatar) => mesh && mesh.transform.IsChildOf(avatar) && Trigger.transform.IsChildOf(avatar);
            /// <summary>How far the sole sinks below the ground, in metres.</summary>
            public float Drop => ((manual ? manualMm : measuredMm) + trimMm) * 0.001f;
        }

        public GameObject menuItem;
        public Method method;
        [Tooltip("上传时就按这双鞋定好站立高度和视角球。留空则保持模型原来的高度。")] public Renderer main;
        public bool mainChosen;
        public bool flatFeet = true;
        public List<Shoe> shoes = new List<Shoe>();

        /// <summary>How much the avatar and its view ball are raised for good at upload, in metres.</summary>
        public float MainDrop(Transform avatar)
        {
            var shoe = main ? shoes.FirstOrDefault(s => s.mesh == main && s.use && s.IsOn(avatar)) : null;
            return shoe == null ? 0 : Mathf.Max(0, shoe.Drop);
        }
    }
}
