namespace UnityEngine
{
    /// A source of Unity's own audio. This game turns Unity's audio off (AudioManager
    /// m_DisableAudio) and plays everything through FMOD, so a source never sounds in the
    /// original either; its settings are still kept and read back.
    public partial class AudioSource
    {
        OniMoono.Engine.AudioSourceNative Source => (OniMoono.Engine.AudioSourceNative)EngineStateOrThrow;

        /// 1 until set (also on a second source of the same object), copied by Instantiate, and
        /// kept while the source is disabled or inactive. A value set is clamped to [0, 1]; NaN
        /// is kept as it is (measured: UnityProbe apigaps "volume").
        public float volume
        {
            get => Source.Volume;
            set => Source.Volume = OniMoono.Engine.AudioSourceNative.ClampVolume(value);
        }
    }
}

namespace OniMoono.Engine
{
    using OniMoono.Assets.TypeTrees;
    using OniMoono.Engine.Serialization;

    internal sealed class AudioSourceNative : BehaviourNative
    {
        public float Volume = 1f;

        public static float ClampVolume(float value) => value < 0f ? 0f : value > 1f ? 1f : value;

        public override void CopyStateFrom(NativeObject source)
        {
            base.CopyStateFrom(source);
            Volume = ((AudioSourceNative)source).Volume;
        }

        public override void Bind(Fields f, IReferenceResolver resolver)
        {
            Serialized = null;
            Volume = f.Float("m_Volume");
        }
    }
}
