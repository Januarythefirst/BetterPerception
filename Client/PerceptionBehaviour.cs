using System;
using UnityEngine;

namespace BetterPerception
{
    public class PerceptionBehaviour : MonoBehaviour
    {
        public PerceptionBehaviour(IntPtr ptr) : base(ptr) { }

        private void Update()
        {
            PerceptionRunner.Tick();
        }
    }
}
