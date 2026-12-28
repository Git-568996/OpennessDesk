using System;
using System.Collections.Generic;
using Siemens.Engineering.CrossReference;

namespace OpennessDesk
{
    internal static class RetireRelations
    {
        // A display name is not an alias resolution. If ReferencedAs is present,
        // require the actual local proxy and a non-contradictory display name.
        internal static bool Direct(object alias, string aliasName, object source, string sourceName,
            object peer, string peerName) =>
            alias == null ? string.IsNullOrEmpty(aliasName) :
            (source.Equals(alias) && (string.IsNullOrEmpty(aliasName) || aliasName == sourceName)) ||
            (peer != null && peer.Equals(alias) && (string.IsNullOrEmpty(aliasName) || aliasName == peerName));

        internal static bool Declaration(Access access) =>
            access == Access.Declaration || access == Access.Multiinstance;

        // The only witnesses are independently verified, direct FB -> FB
        // instance declarations. Calls, shared types and DB observations never
        // contribute links. Require exact objects from this inventory snapshot.
        internal static string InstancePath(RetireBlock db, RetireBlock nested,
            IReadOnlyDictionary<string, RetireBlock> selected,
            Func<RetireBlock, IEnumerable<RetireBlock>> declarations)
        {
            bool Selected(RetireBlock b) => b != null && selected.TryGetValue(b.Name, out var current) && current == b;
            if (!Selected(db) || !Selected(nested) || nested.Kind != "FB" ||
                string.IsNullOrWhiteSpace(db.InstanceOf) || !selected.TryGetValue(db.InstanceOf, out var owner) ||
                !db.IsInstanceOf(owner) || owner == nested) return null;
            var pending = new Queue<RetireBlock>();
            var previous = new Dictionary<RetireBlock, RetireBlock> { [owner] = null };
            pending.Enqueue(owner);
            while (pending.Count != 0)
            {
                var fb = pending.Dequeue();
                foreach (var child in declarations(fb))
                {
                    if (!Selected(child) || child.Kind != "FB" || previous.ContainsKey(child)) continue;
                    previous.Add(child, fb);
                    if (child == nested)
                    {
                        var path = new Stack<string>();
                        for (var item = child; item != null; item = previous[item]) path.Push(item.Key);
                        return string.Join("→", path);
                    }
                    pending.Enqueue(child);
                }
            }
            return null;
        }
    }
}
