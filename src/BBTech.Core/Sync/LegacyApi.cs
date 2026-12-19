namespace BBTech.Core.Sync
{
    /// <summary>
    /// When the desktop uses the older /v1 API (sync upload, master data, laptop history from the server).
    /// Only a USB that is not registered with the Inspection Hub uses it. A registered USB sends everything through /v2
    /// (sealed inspections, events, configuration, staff, restore). Until 2.10.0 a registered USB also called /v1: the
    /// Hub refused every one of those calls (no computer id on the older client), nothing was ever stored by them, and
    /// each saved test added an item to a USB queue that was sent again, whole, after every later test.
    /// The items already on that queue are kept as they are; nothing is deleted.
    /// </summary>
    public static class LegacyApi
    {
        public static bool InUse(bool registeredWithHub) => !registeredWithHub;

        public const string NotUsedMessage =
            "This USB is registered with the Inspection Hub, so records are sent through the Hub connection (see USB & Sync).";
    }
}
