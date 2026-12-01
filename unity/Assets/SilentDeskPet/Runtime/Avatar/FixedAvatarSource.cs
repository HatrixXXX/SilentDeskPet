using UnityEngine;

namespace SilentDeskPet.Avatar
{
    // Baked into the fixed prefab so the player can verify shape-specific data.
    public sealed class FixedAvatarSource : MonoBehaviour
    {
        public string Sha256;
        public bool UsesQMotion;
    }
}
