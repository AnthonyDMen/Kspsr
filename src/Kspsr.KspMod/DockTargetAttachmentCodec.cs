using System;
using System.Globalization;
using System.IO;

namespace Kspsr.KspMod
{
    // Stock surface snapshots are identified by their dedicated srfN field,
    // not by a mandatory node name. Stack attN records still need unique names.
    internal static class DockTargetAttachmentCodec
    {
        internal static DockTargetAttachment Read(string text, string[] flightIds, int ownerIndex, bool surface)
        {
            if (string.IsNullOrWhiteSpace(text)) throw new IOException("Target snapshot is missing an attachment-node record.");
            var fields = text.Split(',');
            if (fields.Length < 2 || fields.Length > 3)
                throw new IOException("Target snapshot has an invalid attachment-node record: " + text);
            AttachNodeSnapshot node;
            try { node = new AttachNodeSnapshot(text); }
            catch (Exception exception) when (exception is FormatException || exception is OverflowException || exception is IndexOutOfRangeException)
            { throw new IOException("Target snapshot has an invalid attachment-node record: " + text, exception); }
            bool anonymous = string.IsNullOrEmpty(node.id);
            if (node.partIdx < -1 || node.partIdx >= flightIds.Length || node.partIdx == ownerIndex ||
                (!surface && (anonymous || node.id == "None")) || (surface && node.id == "None" && node.partIdx != -1))
                throw new IOException("Target snapshot has an invalid " + (surface ? "surface" : "stack") +
                    " attachment endpoint (node=" + node.id + ", partIdx=" + node.partIdx.ToString(CultureInfo.InvariantCulture) +
                    ", ownerIdx=" + ownerIndex.ToString(CultureInfo.InvariantCulture) + ", partCount=" + flightIds.Length.ToString(CultureInfo.InvariantCulture) +
                    ", raw=" + text + ").");
            // Only these detached anonymous sentinels mean no surface connection.
            // An anonymous *attached* surface is real topology and must be kept.
            if (surface && (anonymous || node.id == "None") && node.partIdx == -1) return null;
            return new DockTargetAttachment { nodeId = node.id ?? "",
                attachedPartFlightId = node.partIdx == -1 ? "" : flightIds[node.partIdx], meshName = node.srfAttachMeshName ?? "" };
        }

        internal static bool Matches(string nodeId, string attachedFlightId, string meshName, DockTargetAttachment expected)
        {
            return expected != null && (nodeId ?? "") == expected.nodeId &&
                (attachedFlightId ?? "") == expected.attachedPartFlightId && (meshName ?? "") == (expected.meshName ?? "");
        }
    }
}
