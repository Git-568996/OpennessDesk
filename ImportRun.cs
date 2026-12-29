using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace OpennessDesk
{
    // One instance per project. The original and its restored copy never share commit state.
    internal sealed class ImportRun
    {
        private readonly string scope;
        private readonly Func<bool> modified;
        private readonly Action<string> write;
        private string transaction = "None", item = "", saved = "NotCalled";
        private int committed;
        internal string Stage = "BeforeImport";

        internal ImportRun(bool copy, Func<bool> modified, Action<string> write)
        {
            scope = copy ? "Copy" : "Original";
            this.modified = modified;
            this.write = write;
        }

        internal void Item(int number, int total, string kind, string name)
        {
            Stage = "ImportItem";
            item = $" Item={number}/{total} Kind={kind} Name={name}";
        }

        private string State(string dirty) =>
            $"project scope={scope} stage={Stage} Modified={dirty} Transaction={transaction} CommittedParts={committed} Save={saved}" +
            (Stage == "ImportItem" ? item : "");

        internal void Mark(string stage, string detail = "")
        {
            Stage = stage;
            write(State(modified().ToString()) + detail);
        }

        internal static void Warn(string text)
        {
            try { Console.Error.WriteLine(text); }
            catch (IOException) { /* Preserve the first error even with a broken pipe. */ }
            catch (ObjectDisposedException) { }
        }

        // Never mask the first SDK error or claim that a released transaction has restored
        // the entire project. Even a successful rollback need not clear IsModified.
        internal void Failed(Exception error, Func<string> review = null)
        {
            string dirty;
            try { dirty = modified().ToString(); }
            catch (Exception) { dirty = "Unknown"; }
            string message = State(dirty) + " Failure=" + error.GetType().Name;
            if (review != null)
            {
                try { message += " StructureSHA256=" + review(); }
                catch (Exception) { message += " StructureSHA256=Unknown"; }
            }
            if (scope == "Original")
                message += "  用 status 核对时，请确认原界面仍打开，PID、工程与 PLC 均相同。重开不能还原当时的内存状态。结构摘要不能证明内容相同或已回滚。" +
                    (committed > 0 && saved != "Verified" ? "已有事务提交，请检查是否有部分修改。" : "") +
                    "不要直接保存、丢弃或重试。";
            try { write(message); }
            catch (Exception) { Warn(message); }
        }

        // The transaction must be disposed before any compilation. Keep the first
        // exception if a second failure occurs during disposal.
        private void Part<T>(string name, Action guard, Func<string, T> open, Action work,
            Func<T, bool> canCommit, Action<T> commit) where T : IDisposable
        {
            Stage = "Before" + name;
            guard();
            var tx = open(name);
            transaction = "Active";
            bool requested = false;
            try
            {
                Stage = name == "Retire" || name == "Delete" ? name : "Import" + name;
                work();
                Stage = "CheckCommit";
                guard();
                if (!canCommit(tx)) throw new InvalidOperationException("博图事务不能提交。");
                Stage = "RequestCommit";
                commit(tx);
                requested = true;
                Stage = "Dispose";
            }
            finally
            {
                try
                {
                    tx.Dispose();
                    transaction = requested ? "Committed" :
                        Stage == "RequestCommit" ? "CommitUnknown" : "ReleasedWithoutCommit";
                }
                catch (Exception ex)
                {
                    transaction = "DisposeFailed";
                    if (requested) throw;
                    transaction += ":" + ex.GetType().Name;
                }
            }
            committed++;
            Mark("After" + name);
        }

        internal void Import<T>(Imports inputs, Action guard, Func<string, T> open, Action<int, int> apply,
            Func<T, bool> canCommit, Action<T> commit, Action compileTypes) where T : IDisposable
        {
            if (inputs.TypeCount > 0)
            {
                Part("Types", guard, open, () => apply(0, inputs.TypeCount), canCommit, commit);
                Stage = "CompileTypes";
                guard();
                compileTypes();
                Mark("TypesCompiled");
            }
            Part("Batch", guard, open, () => apply(inputs.TypeCount, inputs.Count), canCommit, commit);
        }

        internal void DirectDelete<T>(Action guard, Func<string, T> open, Action execute,
            Func<T, bool> canCommit, Action<T> commit) where T : IDisposable
        {
            if (scope != "Original") throw new InvalidOperationException("直接删除仅适用于当前原工程。");
            Part("Delete", guard, open, execute, canCommit, commit);
        }

        internal void DirectEdit<T>(string action, Action guard, Func<string, T> open, Action execute,
            Func<T, bool> canCommit, Action<T> commit) where T : IDisposable
        {
            if (scope != "Original") throw new InvalidOperationException("直接修改仅适用于当前原工程。");
            Part(action, guard, open, execute, canCommit, commit);
        }

        internal void Retire<T>(RetireRun retirement, IRetireStore store, Action guard, Func<string, T> open,
            Func<T, bool> canCommit, Action<T> commit) where T : IDisposable
        {
            if ((scope == "Original") != retirement.Original || !retirement.CanDelete)
                throw new UnauthorizedAccessException("禁止跨工程执行或未经完整预检的退役操作。");
            Part("Retire", guard, open, () => retirement.Delete(store, guard), canCommit, commit);
        }

        internal string Finish(Action guard, Func<string> compile, string expected, Action save, Action verify)
        {
            Stage = "Compile";
            guard();
            string actual = compile();
            Stage = "Compare";
            if (expected != null && expected != actual)
                throw new InvalidOperationException("原工程的块和类型与副本清单不符。");
            Mark("BeforeSave");
            Save(guard, save, verify);
            return actual;
        }

        internal void Save(Action guard, Action save, Action verify)
        {
            guard();
            Stage = "Save";
            saved = "Called";
            save();
            saved = "Returned";
            Stage = "VerifySave";
            verify();
            saved = "Verified";
            Mark("AfterSave");
        }

        // A read-only comparison of identity and consistency, never a source checksum.
        internal static string StructureId(IEnumerable<(string Kind, int Number, string Name, bool Consistent)> rows)
        {
            using (var bytes = new MemoryStream())
            using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true))
            using (var sha = SHA256.Create())
            {
                foreach (var row in rows.OrderBy(r => r.Kind, StringComparer.Ordinal)
                    .ThenBy(r => r.Number).ThenBy(r => r.Name, StringComparer.Ordinal).ThenBy(r => r.Consistent))
                {
                    writer.Write(row.Kind);
                    writer.Write(row.Number);
                    writer.Write(row.Name);
                    writer.Write(row.Consistent);
                }
                writer.Flush();
                return BitConverter.ToString(sha.ComputeHash(bytes.ToArray())).Replace("-", "");
            }
        }
    }
}
