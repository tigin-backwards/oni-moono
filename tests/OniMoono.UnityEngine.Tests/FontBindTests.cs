using System;
using OniMoono.Assets.TypeTrees;
using OniMoono.Engine.Text;
using Xunit;
using Object = UnityEngine.Object;

namespace OniMoono.Tests
{
    public class FontBindTests : EngineTest
    {
        sealed class NullResolver : OniMoono.Engine.Serialization.IReferenceResolver
        {
            public Object Resolve(PPtr pptr) => pptr.IsNull ? null : throw new InvalidOperationException("Unexpected reference " + pptr);
        }

        /// A Font as Unity 2017.1 serialized it: no m_UseLegacyBoundsCalculation nor
        /// m_ShouldRoundAdvanceValue (Unity Explorer's UI bundle, CONSOLA and arial).
        static Fields Unity2017Font()
        {
            var f = new Fields();
            f.Add("m_Name", "CONSOLA");
            f.Add("m_LineSpacing", 18.75f);
            f.Add("m_DefaultMaterial", default(PPtr));
            f.Add("m_FontSize", 16f);
            f.Add("m_Texture", default(PPtr));
            f.Add("m_AsciiStartOffset", 0);
            f.Add("m_Tracking", 1f);
            f.Add("m_CharacterSpacing", 0);
            f.Add("m_CharacterPadding", 1);
            f.Add("m_ConvertCase", -2);
            f.Add("m_CharacterRects", Array.Empty<object>());
            f.Add("m_KerningValues", Array.Empty<object>());
            f.Add("m_PixelScale", 0.1f);
            f.Add("m_FontData", Array.Empty<byte>());
            f.Add("m_Ascent", 15f);
            f.Add("m_Descent", -4f);
            f.Add("m_DefaultStyle", 0u);
            f.Add("m_FontNames", new object[] { "Consolas" });
            f.Add("m_FallbackFonts", Array.Empty<object>());
            f.Add("m_FontRenderingMode", 0);
            return f;
        }

        [Fact]
        public void FontWithoutLaterFieldsBindsWithTheirDefaults()
        {
            var font = new FontNative();
            font.Bind(Unity2017Font(), new NullResolver());
            Assert.True(font.ShouldRoundAdvanceValue);
            Assert.True(font.Dynamic);
            Assert.Equal(16f, font.FontSize);
        }

        [Fact]
        public void SavedShouldRoundAdvanceValueIsKept()
        {
            var f = Unity2017Font();
            f.Add("m_UseLegacyBoundsCalculation", false);
            f.Add("m_ShouldRoundAdvanceValue", false);
            var font = new FontNative();
            font.Bind(f, new NullResolver());
            Assert.False(font.ShouldRoundAdvanceValue);
        }
    }
}
