using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpennessDesk
{
    internal static partial class Tests
    {
        // No actual dialog, installed policy, console redirection or application log.
        private static void CheckConfirmations()
        {
            var policy = new Policy();
            var status = new Request(new[] { "status" });
            var export = new Request(new[] { "export" });
            var trial = new Request(new[] { "trial" });
            Check(status.NeedsConfirmation(policy, 0) && export.NeedsConfirmation(policy, 0) &&
                trial.NeedsConfirmation(policy, 0), "default reads and trial request confirmation");
            string instructions = Guide.Text(() => policy, "mock.exe");
            Check(instructions.Contains("--review-retire") && instructions.Contains("--retire") &&
                instructions.Contains("预审不授予删除或下载权限") && !instructions.Contains("且每次本人确认"),
                "guide separates retirement preview, approval and trial download");
            Check(instructions.Contains("cleanup --plc <名称> --retire 受审.tsv") &&
                instructions.Contains("code-edit、copy-edit、trial、archive、compile、save") &&
                instructions.Contains("禁止附加导入、下载、启停") && !instructions.Contains("不能跳过删除确认"),
                "guide distinguishes explicit original cleanup from import or retirement on a copy");
            Check(instructions.Contains("pwm-status --plc <名称>") &&
                instructions.Contains("pwm-preview --plc <名称> <相对.tsv>") && instructions.Contains("均需 status、export 权限") &&
                instructions.Contains("硬件原始数据、PLC 变量名和地址") &&
                instructions.Contains("pwm-verify --plc <名称> <相对.tsv> 需要 status、export、archive、trial 权限") &&
                instructions.Contains("仅在还原副本编译硬件和软件") && instructions.Contains("不写回原工程") &&
                instructions.Contains("pwm-apply --plc <名称> <相对.tsv>") &&
                instructions.Contains("configure、status、export、archive、trial、compile") &&
                instructions.Contains("授权和副本核验均不能证明字段可写"),
                "guide distinguishes read-only PWM queries, copy verification and write permissions");
            Check(instructions.Contains(Guide.PermissionRules) && instructions.Contains("混合输入两者都要") &&
                !Policy.Actions.Any(o => o.Title.Contains("PWM") || o.Detail.Contains("PWM")),
                "configuration is a shared domain, not a feature permission");
            string Title(params string[] args) => Program.ConfirmationTitle(new Request(args));
            Check(Title("apply", "scl:A.scl") == "代码修改" && Title("apply", "ua:A.xml:Server") == "组态配置" &&
                Title("apply", "scl:A.scl", "ua:A.xml:Server") == "代码修改和组态配置" &&
                Title("cleanup", "--plc", "Lab", "--retire", "Plan.tsv") == "删除并保存原工程" &&
                Title("trial", "--plc", "Lab", "--retire", "Plan.tsv") == "副本删除" &&
                Title("trial-download", "--plc", "Lab", "--retire", "Plan.tsv") == "副本删除及仿真下载" &&
                Title("pwm-apply", "--plc", "Lab", "Plan.tsv") == "组态配置预检", "confirm actual scope of change");
            Check(LogView.Parse("2026-01-01T00:00:00Z\ttrial\tretire stage=DeletePending").Result == "副本块退役",
                "retirement history remains filterable");
            Check(LogView.Parse("2026-01-01T00:00:00Z\tcleanup\tretire scope=Original stage=DeletePending").Result == "原工程清理"
                && LogView.Parse("2026-01-01T00:00:00Z\tcleanup\tretire scope=Copy stage=DeletePending").Result == "副本块退役",
                "rehearsal and original have distinct audit labels");
            Check(Program.PermissionStatus(policy).Contains(Guide.AskOrder) && instructions.Contains(Guide.AskOrder) &&
                Guide.AskOrder.Contains("经宿主许可后先启动对应命令") && Guide.AskOrder.Contains("启动前不要等待工具弹窗") &&
                !instructions.Contains("遇到 Ask，等待"), "host permission then launch then desktop confirmation");
            Check(instructions.Contains("宿主拦截启动") && instructions.Contains("不代表获准") &&
                instructions.Contains("不重试、不放宽权限") && instructions.Contains("不得代替操作者点击") &&
                instructions.Contains("Modified=True") && instructions.Contains("丢弃"),
                "host block, desktop decision and unsaved changes are separate");

            var phases = new List<string>();
            void Denied(bool interactive, Func<Action<bool>, bool> prompt, string reason)
            {
                phases.Clear();
                try { Program.ConfirmOnce(interactive, prompt, phases.Add); }
                catch (UnauthorizedAccessException ex)
                {
                    Check(ex.Message.StartsWith("Ask=" + reason + " "), "reason " + reason);
                    return;
                }
                throw new Exception("Unexpected approval " + reason);
            }
            Denied(false, shown => { throw new Exception("unexpected dialog"); }, "NonInteractive");
            Check(phases.Count == 0, "no prompt in noninteractive session");
            Denied(true, shown => false, "NotVisible");
            Denied(true, shown => true, "NotVisible");
            Check(phases.Count == 1 && phases[0].StartsWith("Ask=Opening "), "no waiting signal without visible prompt");
            Denied(true, shown => { shown(false); return false; }, "Cancelled");
            Check(phases.Count == 2 && phases[1].StartsWith("Ask=Shown Foreground=False "),
                "background prompt can still be cancelled");
            const string time = "2026-01-01T00:00:00Z\tstatus\t";
            Check(LogView.Parse(time + phases[0]).Result == "准备确认" &&
                LogView.Parse(time + phases[1]).Result == "等待确认" &&
                LogView.Parse(time + "confirmed").Result == "人工确认", "pending and confirmed history are distinct");

            phases.Clear();
            Program.ConfirmOnce(true, shown => {
                Check(phases.Single().StartsWith("Ask=Opening "), "opening precedes dialog");
                shown(true);
                return true;
            }, phases.Add);
            Check(phases.Count == 2 && phases.Last().StartsWith("Ask=Shown Foreground=True ") &&
                status.NeedsConfirmation(policy, 0), "one confirmation confers no persistent grant");
            bool opened = false;
            Reject<InvalidOperationException>(() => Program.ConfirmOnce(true, shown => {
                opened = true;
                return false;
            }, phase => { throw new IOException(); }));
            Check(!opened, "failure to log the opening prevents prompting");
            Reject<InvalidOperationException>(() => Program.ConfirmOnce(true, shown => {
                shown(true);
                return true;
            }, phase => { if (phase.StartsWith("Ask=Shown ")) throw new IOException(); }));
            try
            {
                Program.ConfirmOnce(true, shown => { throw new InvalidOperationException("private details"); }, phases.Add);
                throw new Exception("missing prompt failure");
            }
            catch (InvalidOperationException ex)
            {
                Check(ex.Message.StartsWith("Ask=Failed ") && !ex.Message.Contains("private details"),
                    "dialog failure is not a user decision and does not echo private data");
            }
            policy.Modes["status"] = policy.Modes["trial"] = Mode.Allow;
            Check(!status.NeedsConfirmation(policy, 0) && trial.NeedsConfirmation(policy, 0), "Ask dependency remains in force");
            policy.Modes["archive"] = Mode.Deny;
            Reject<UnauthorizedAccessException>(() => trial.NeedsConfirmation(policy, 0));

            // One decision covers the request, including staged inputs and all
            // the dependencies introduced by writing back the original.
            foreach (var request in new[] {
                new Request(new[] { "apply", "--compile-types", "udt:A.udt", "scl:B.scl", "ua:U.xml:Server" }),
                new Request(new[] { "compile" })
            })
            {
                var direct = new Policy();
                var keys = request.RequiredFor(direct).Select(o => o.Key).ToArray();
                Check(keys.Contains("save") && keys.Contains("compile") && keys.Contains("archive"),
                    "saving commands include save and archive " + request.Command);
                int dialogs = 0;
                void Decide()
                {
                    if (request.NeedsConfirmation(direct, 0))
                        Program.ConfirmOnce(true, shown => { ++dialogs; shown(true); return true; }, _ => { });
                }
                foreach (var key in keys) direct.Modes[key] = Mode.Allow;
                Decide();
                Decide();
                Check(dialogs == 0, "repeated requests with direct grants run without confirmation " + request.Command);
                foreach (var key in keys)
                {
                    direct.Modes[key] = Mode.Ask;
                    Decide();
                    Check(dialogs == 1, "single Ask prompts once for " + key);
                    dialogs = 0;
                    direct.Modes[key] = Mode.Allow;
                }
                foreach (var key in keys) direct.Modes[key] = Mode.Ask;
                Decide();
                Check(dialogs == 1, "all Ask dependencies combined into one confirmation " + request.Command);
                foreach (var key in keys)
                {
                    direct.Modes[key] = Mode.Deny;
                    Reject<UnauthorizedAccessException>(Decide);
                    Check(dialogs == 1, "denial blocks before any extra confirmation " + key);
                    direct.Modes[key] = Mode.Ask;
                }
            }
        }
    }
}
