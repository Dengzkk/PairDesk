using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        static async Task V051Tests() {
            // 1. Shared board: structured artifact, monotonic versions, diff, non-destructive rollback, context switch, secret guard.
            var cb = await DiscussionRoom();
            var item = cb.SaveBoardItem(null, "契约", "支付接口约定", "超时 3 秒；失败只重试 1 次。", "初稿", true);
            Pass(item.Version == 1 && item.History.Count == 1 && cb.State.Board.Count == 1, "Board item starts at v1 with initial revision snapshot");
            cb.SaveBoardItem(item, "契约", "支付接口约定", "超时 5 秒；失败最多重试 2 次。", "业务要求放宽超时", true);
            var diff = cb.BoardItemDiff(item, 1, 2);
            Pass(item.Version == 2 && item.History.Count == 2 && diff.Added > 0 && diff.Removed > 0, "Board update creates v2 and real line diff against v1");
            cb.RollbackBoard(item, 1, true);
            Pass(item.Version == 3 && item.Content.Contains("超时 3 秒") && item.History.Count == 3 && item.History.Any(h => h.Version == 2),
                "Board rollback generates a new version without rewriting intermediate history");
            Reject(() => cb.RollbackBoard(item, 1, false), "Board rollback requires explicit confirmation flag");
            string boardCtx = cb.BoardContext() == null ? "" : Util.Json.Serialize(cb.BoardContext());
            string ctxPayload = Clients.ContextPayload(cb.Active, "按约定实现接口", new List<Attachment>(), "", new List<string>(), null, 1, null, null, cb.BoardContext());
            Pass(boardCtx.Contains("支付接口约定") && boardCtx.Contains("\"version\":3") && ctxPayload.Contains("支付接口约定"),
                "Enabled board items are serialized with version into model context payload");
            cb.ToggleBoardItem(item, false);
            Pass(cb.BoardContext() == null, "Disabling board item excludes it from outbound model context");
            cb.ToggleBoardItem(item, true);
            int beforeSecret = cb.State.Board.Count;
            Reject(() => cb.SaveBoardItem(null, "产物", "误粘贴密钥", "Authorization 用 sk-0123456789abcdefghijklmn 访问", "", true),
                "Board refuses content containing API keys before it can enter shared context");
            Pass(cb.State.Board.Count == beforeSecret, "Rejected secret board entry leaves board unchanged");
            cb.Save();
            var reopened = new Controller(cb.Store.Folder);
            await reopened.Open(cb.Project.Root);
            Pass(reopened.State.Board.Count == 1 && reopened.State.Board[0].Version == 3 && reopened.State.Board[0].History.Count == 3,
                "Board and full version history persist across controller restart");

            // 2. Role permissions: modify-only proposer routing, review-only reviewer pool, final approver gate, code change version numbers.
            var cp = await DiscussionRoom();
            cp.Active.Mode = 2;
            var A = cp.Settings.Agents[0]; A.Name = "只提案"; A.CanPropose = true; A.CanModify = false; A.CanReview = false;
            var B = cp.Settings.Agents[1]; B.Name = "只改码"; B.CanPropose = true; B.CanModify = true; B.CanReview = false;
            var C = cp.Settings.Agents[2]; C.Name = "终审员"; C.CanPropose = false; C.CanModify = false; C.CanReview = true; C.FinalApprover = true;
            cp.Active.Members = new List<string> { A.Id, B.Id, C.Id };
            string rel = "perm.txt", full = Path.Combine(cp.Project.Root, rel);
            File.WriteAllText(full, "mode = old"); await cp.Refresh(true); cp.Attach(rel, 1, 1);
            string planJson = Util.Json.Serialize(new { summary = "把 mode 改成 new", edits = new[] { new { before = "mode = old", after = "mode = new" } } });
            var permCalls = Script(cp, planJson, "结论：通过\n终审员检查通过");
            await cp.Ask("修改 mode。");
            var pm = cp.Active.Messages.Last(x => x.Proposal != null);
            Pass(permCalls.Count == 2 && pm.Name == "只改码" && pm.Proposal.Need == 1 && pm.Proposal.Reviewed == 1 && permCalls[1].Length > 0,
                "Permission routing picks CanModify member as proposer even when listed second and skips non-reviewers");
            Pass(pm.Proposal.FinalNeed == 1 && pm.Proposal.FinalPass == 1 && pm.Proposal.FinalReady, "FinalApprover approve satisfies final gate");
            cp.Decide(pm, true, true);
            Pass(File.ReadAllText(full).Contains("mode = new") && cp.State.Changes[0].Version >= 1, "Approved proposal writes and records code change version number");
            int vFirst = cp.State.Changes[0].Version;

            await cp.Refresh(true); cp.Attach(rel, 1, 1);
            string planJson2 = Util.Json.Serialize(new { summary = "再改为 final", edits = new[] { new { before = "mode = new", after = "mode = final" } } });
            Script(cp, planJson2, "结论：反对\n终审确认人认为 final 会破坏兼容性");
            await cp.Ask("改成 final。");
            var pm2 = cp.Active.Messages.Last(x => x.Proposal != null);
            Pass(pm2.Proposal.Status == "pending" && !pm2.Proposal.FinalReady && pm2.Proposal.FinalPass == 0,
                "FinalApprover rejection leaves proposal blocked even after all reviews answered");
            Reject(() => cp.Decide(pm2, true, true), "Decide refuses to write when FinalApprover has not approved");
            Pass(File.ReadAllText(full).Contains("mode = new") && cp.State.Changes[0].Version == vFirst,
                "Blocked final approval leaves files and version history untouched");

            // No CanModify member selected: fail before spending a single model call.
            cp.Active.Members = new List<string> { A.Id, C.Id };
            var zeroCalls = Script(cp);
            bool blockedNoModify = false;
            try { await cp.Ask("再改一次。"); } catch (Exception ex) { blockedNoModify = ex.Message.Contains("改代码") && zeroCalls.Count == 0; }
            Pass(blockedNoModify, "Mode 2 with no CanModify member errors before any model call");

            // 3. Per-run token budget stops further calls before another model is contacted.
            var ct = await DiscussionRoom();
            ct.Active.Mode = 0;
            ct.Active.Members = new List<string> { ct.Settings.Agents[0].Id, ct.Settings.Agents[1].Id, ct.Settings.Agents[2].Id };
            ct.State.RunTokenBudget = 150000;
            int modelCalls = 0;
            ct.Send = (a, sys, p, l, s, k) => { modelCalls++; return Task.FromResult(new Answer { Text = "收到，继续讨论这个话题", Model = "budget-mock", Tokens = 100000 }); };
            await ct.Ask("大家依次谈谈看法");
            Pass(modelCalls == 2 && ct.Active.Messages.Any(x => x.Kind == "error" && x.Text.Contains("本轮已累计消耗")),
                "Token budget halts a multi-member run mid-flight without invoking remaining agents");

            // 4. Discussion permissions: lead must be CanPropose and reviewers must be CanReview (default unchanged).
            var cd = await DiscussionRoom();
            var d0 = cd.Settings.Agents[0]; d0.CanPropose = false; d0.CanModify = false; d0.CanReview = true; // reviewer-only, listed first
            var d1 = cd.Settings.Agents[1]; d1.CanPropose = true; d1.CanModify = true; d1.CanReview = false; // proposer-only, listed second
            var d2 = cd.Settings.Agents[2]; d2.CanPropose = true; d2.CanModify = false; d2.CanReview = true; // reviewer
            cd.Active.Members = new List<string> { d0.Id, d1.Id, d2.Id };
            var dCalls = Script(cd, Plan("d1 给出的方案"), Vote(), Vote());
            await cd.Ask("讨论一个最小可行方案。");
            Pass(dCalls.Count == 3 && cd.Active.Messages.Any(m => m.Discussion != null && m.Discussion.Rounds.Count > 0 && m.Discussion.Rounds[0].Turns.Count > 0 && m.Discussion.Rounds[0].Turns[0].Name == d1.Name),
                "Discussion automatically promotes CanPropose member to lead and excludes reviewer-only member from lead role");

            var ignoreOpts = Clients.CodexExecOptions("C:\\temp\\pd", new HashSet<string> { "multi_agent" }, new[] { "srv_a" }, "gpt-test", true);
            GifEncoderSelfTest();
            Pass(ignoreOpts.Contains("--ignore-user-config") && ignoreOpts.Contains("--web-search") && !ignoreOpts.Any(x => x.StartsWith("mcp_servers.", StringComparison.Ordinal)),
                "Codex ignore-user-config mode uses native isolation and skips mcp -c overrides");
        }
    }
}
