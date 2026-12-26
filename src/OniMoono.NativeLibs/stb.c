// stb: the image decoder and encoder (src/OniMoono.UnityEngine/Core/StbImage.cs), both headers'
// implementations with their C API exported.
#if defined(_WIN32)
// (File names in UTF-8, as BRUTAL's stb.dll takes them.)
#define STBI_WINDOWS_UTF8
#define STBIW_WINDOWS_UTF8
#define STBIDEF __declspec(dllexport)
#define STBIWDEF __declspec(dllexport)
#endif
#define STB_IMAGE_IMPLEMENTATION
#define STB_IMAGE_WRITE_IMPLEMENTATION
#include "stb_image.h"
#include "stb_image_write.h"
