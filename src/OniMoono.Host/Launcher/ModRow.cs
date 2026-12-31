#nullable enable
using System;

// (The unit tests compile this file without the Mods page, which fills these in.)
#pragma warning disable CS0649

namespace OniMoono.Host.Launcher
{
    /// One installed mod as the Mods page shows it.
    internal sealed class ModRow
    {
        public required ModsFile.Entry Entry;
        public ulong WorkshopId;
        /// Its title as mods.json or the Workshop has it: rich text, drawn styled (RichText).
        public string Title = "";
        /// The title's visible text, its tags gone: search, sorting, screen readers, logs.
        public string Name => RichText.Strip(Title);
        public string? Version, Folder;
        public WorkshopItem? Item;
        public WorkshopDetails? Details;
        public ModReview? Review;
        /// Who uploaded it (a Workshop mod's; null while unknown, and for local mods).
        public ModAuthor? Author;
        public bool On;
        public bool Local => Entry.Platform != ModsFile.Steam;
        /// Steam has a newer upload than the one installed.
        public bool Outdated;
        /// When it was added (a Workshop mod: subscribed, from Steam; a local one: its folder made)
        /// and last updated (the Workshop's upload, or the folder's last write), for the sorts.
        public DateTime? Added, Updated;
        /// Its place in the game's mods.json (the game adds new mods at the end).
        public int ListIndex;
        /// Subscribed on Steam but not in the game's mods.json yet: with Update before Play on the
        /// launcher adds it (off) once Steam has installed it (ModUpdates.Add), else the game does
        /// at its start; it can't be turned on until then.
        public bool Pending;
        /// Steam answered for the item that it is gone from the Workshop or private.
        public bool Gone => Details is { OnWorkshop: false };
        /// Broken on this game version: onimaxxing found it broken by the update or not
        /// loading on this build.
        public bool Broken => Review is { } r && (r.Broken || r.NotLoading);
        /// onimaxxing hasn't reviewed the upload Steam has.
        public bool Unreviewed => !Local && (Review == null || !Review.Reviewed);
        /// What the launcher knows of its versions (ModHistory), and a local mod's GitHub source.
        public InstalledMod? History;
        public ModSource? Source;
        /// Steam's install or the game's copy lacks files Steam recorded (WorkshopFiles): why,
        /// for the log; null when whole or not checked.
        public string? FilesMissing;
    }
}
