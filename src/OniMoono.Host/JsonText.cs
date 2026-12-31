#nullable enable
using System;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace OniMoono.Host
{
    /// JSON read from a file or the network. A repeated name (an edited file) throws JsonException
    /// here, as any other damage does: JsonNode.Parse alone takes it, and the first look into the
    /// object then throws ArgumentException.
    internal static class JsonText
    {
        static readonly JsonDocumentOptions strict = new() { AllowDuplicateProperties = false };
        /// Comments and commas at the end taken too, for files a person edits.
        static readonly JsonDocumentOptions edited = new() { AllowDuplicateProperties = false, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

        public static JsonNode? Parse(string json) => JsonNode.Parse(json, documentOptions: strict);

        public static JsonNode? Parse(ReadOnlySpan<byte> json) => JsonNode.Parse(json, documentOptions: strict);

        public static JsonNode? ParseEdited(string json) => JsonNode.Parse(json, documentOptions: edited);
    }
}
