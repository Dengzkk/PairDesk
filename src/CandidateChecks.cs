using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace PairDesk {
    public sealed class CandidateCase {
        public string Name="",Input="",Expected="",Before="",After="",Outcome="未验证";
        public bool BeforePassed,AfterPassed;
    }
    internal sealed class CandidateCheck {
        internal string Name,Input,Expected,Expression;
    }
    internal sealed class CandidateObservation {
        internal string Status="unverified",Output="";
        internal int ExitCode=-1;
        internal long Milliseconds;
        internal List<string> Values=new List<string>();
        internal List<bool> Errors=new List<bool>();
        internal bool Complete {get{return Status=="passed"||Status=="failed"||Status=="exception";}}
    }
    internal static class CandidateChecks {
        internal const string Help="// 每行一项，全部必测。用例名 | 输入说明 | 预期字符串 | C# 5 表达式";
        internal static readonly string[] Example={
            @"正数均值 | [-3, 0, 2, 3] | 2.50 | CalcService.AveragePositive(new List<int>{-3,0,2,3}).ToString(""F2"", global::System.Globalization.CultureInfo.InvariantCulture)",
            @"无正数 | [-1, 0] | 0.00 | CalcService.AveragePositive(new List<int>{-1,0}).ToString(""F2"", global::System.Globalization.CultureInfo.InvariantCulture)",
            @"中点舍入 | 199 个 1 和 1 个 2 | 1.01 | CalcService.AveragePositive(Enumerable.Repeat(1,199).Concat(new[]{2}).ToList()).ToString(""F2"", global::System.Globalization.CultureInfo.InvariantCulture)",
            @"大额折扣 | 2147483647 分，折扣 0% | 2147483647 | CalcService.DiscountedPrice(int.MaxValue,0)",
            @"分页溢出 | [10, 20, 30]，第 2147483647 页，每页 2 条 | 0 | CalcService.Page(new List<int>{10,20,30},int.MaxValue,2).Count"
        };
        internal static List<CandidateCheck> Parse(string spec){
            Util.Require(!String.IsNullOrWhiteSpace(spec)&&spec.Length<=16000,"请填写 1–16,000 字的本地验收用例。");
            Util.Require(!Util.Sensitive(spec),"测试内容疑似含有敏感信息，请先移除。");
            var checks=new List<CandidateCheck>();int number=0;
            foreach(var raw in spec.Replace("\r\n","\n").Split('\n')){
                number++;string line=raw.Trim();
                if(line.Length==0||line.StartsWith("//",StringComparison.Ordinal))continue;
                var fields=line.Split(new[]{'|'},4).Select(s=>s.Trim()).ToArray();
                Util.Require(fields.Length==4&&fields.All(s=>s.Length>0)&&fields[0].Length<=80&&fields[1].Length<=500&&
                    fields[2].Length<=512&&fields[3].Length<=3000&&line.IndexOfAny(new[]{'\r','\0','\u0085','\u2028','\u2029'})<0,
                    "第 "+number+" 行需要完整的用例名、输入说明、预期字符串和 C# 表达式，使用 | 分隔。");
                Util.Require(!checks.Any(c=>c.Name==fields[0]),"用例名重复，请修改第 "+number+" 行。");
                Util.Require(OneExpression(fields[3]),"第 "+number+" 行仅支持单个 C# 表达式。请移除语句、指令、注释或不配对的括号。");
                checks.Add(new CandidateCheck{Name=fields[0],Input=fields[1],Expected=fields[2],Expression=fields[3]});
            }
            Util.Require(checks.Count>=1&&checks.Count<=24,"请添加 1–24 条必测用例。仅有说明或注释无法验证。");
            return checks;
        }
        // Preserve the generated lambda and assertion boundaries. This checks syntax
        // boundaries only. The code itself still requires preview and OS isolation.
        static bool OneExpression(string text){
            var stack=new Stack<char>();
            for(int i=0;i<text.Length;i++){
                char ch=text[i];char next=i+1<text.Length?text[i+1]:'\0';
                if(ch=='"'||ch=='\''){
                    bool verbatim=ch=='"'&&i>0&&text[i-1]=='@',closed=false;
                    while(++i<text.Length){
                        if(!verbatim&&text[i]=='\\'){i++;continue;}
                        if(text[i]!=ch)continue;
                        if(verbatim&&i+1<text.Length&&text[i+1]=='"'){i++;continue;}
                        closed=true;break;
                    }
                    if(!closed)return false;
                }else if(ch=='('||ch=='{'||ch=='[')stack.Push(ch=='('?')':ch=='{'?'}':']');
                else if(ch==')'||ch=='}'||ch==']'){if(stack.Count==0||stack.Pop()!=ch)return false;}
                else if(ch==';'||ch=='#'||ch=='\\'||ch=='/'&&(next=='/'||next=='*')||ch=='*'&&next=='/')return false;
            }
            return stack.Count==0&&!text.Contains("PairDeskChecks");
        }
        static string Literal(string text){return "@\""+text.Replace("\"","\"\"")+"\"";}
        // The approved expression is the sole editable code slot. The host independently
        // checks the number, order, expected values and exit code instead of trusting PASS.
        internal static string Driver(List<CandidateCheck> checks,string id){
            var code=new StringBuilder(@"using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using Expr = global::System.Linq.Expressions.Expression;
using Assertion = global::System.Linq.Expressions.Expression<global::System.Func<object>>;

internal static class PairDeskChecks {
    const string Run = ""PD8|"+id+@"|"";
    static int failed, errors;
    // Mark an executed project member, not a string, constant or short-circuited branch.
    sealed class ProjectProbe : global::System.Linq.Expressions.ExpressionVisitor {
        public bool Seen;
        Expr Mark(Expr node, global::System.Type owner) {
            if (owner == null || owner.Assembly != typeof(PairDeskChecks).Assembly ||
                owner == typeof(PairDeskChecks) || owner.DeclaringType == typeof(PairDeskChecks) ||
                owner.IsDefined(typeof(global::System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)) return node;
            global::System.Action mark = () => Seen = true;
            return Expr.Block(Expr.Invoke(Expr.Constant(mark)), node);
        }
        protected override Expr VisitMethodCall(global::System.Linq.Expressions.MethodCallExpression node) {
            return Mark(base.VisitMethodCall(node), node.Method.DeclaringType);
        }
        protected override Expr VisitMember(global::System.Linq.Expressions.MemberExpression node) {
            return Mark(base.VisitMember(node), node.Member.DeclaringType);
        }
    }
    static void Check(int index, string name, string input, string expected, Assertion expression) {
        string value;
        bool error = false;
        try {
            var probe = new ProjectProbe();
            var evaluate = (Assertion)probe.Visit(expression);
            object item = evaluate.Compile()();
            value = item == null ? ""<null>"" : global::System.Convert.ToString(item, global::System.Globalization.CultureInfo.InvariantCulture);
            if (!probe.Seen) { error = true; errors++; value = ""未执行项目方法或成员""; }
            if (value == null || value.Length > 512) throw new global::System.InvalidOperationException(""Result exceeds 512 characters"");
        } catch (global::System.Exception ex) {
            error = true;
            errors++;
            value = ex.GetType().FullName;
        }
        if (!error && !global::System.String.Equals(value, expected, global::System.StringComparison.Ordinal)) failed++;
        string encoded = global::System.Convert.ToBase64String(new global::System.Text.UTF8Encoding(false, true).GetBytes(value));
        global::System.Console.WriteLine(Run + index + (error ? ""|E|"" : ""|V|"") + encoded);
    }
    public static int Main() {
        global::System.Threading.Thread.CurrentThread.CurrentCulture = global::System.Globalization.CultureInfo.InvariantCulture;
        global::System.Threading.Thread.CurrentThread.CurrentUICulture = global::System.Globalization.CultureInfo.InvariantCulture;
");
            code.AppendLine("        global::System.Console.WriteLine(Run + \"start|"+checks.Count+"\");");
            for(int i=0;i<checks.Count;i++){
                var c=checks[i];
                code.AppendLine("        Check("+i+", "+Literal(c.Name)+", "+Literal(c.Input)+", "+Literal(c.Expected)+",");
                code.AppendLine("            () => (object)("+c.Expression+"));");
            }
            code.AppendLine("        global::System.Console.WriteLine(Run + \"done|"+checks.Count+"\");");
            code.AppendLine("        return errors > 0 ? 2 : failed > 0 ? 1 : 0;");
            return code.AppendLine("    }").AppendLine("}").ToString();
        }
        static string SafeOutput(string value){
            return Util.Sensitive(value)?"输出含疑似凭据，未保留。":Util.Clip(value,12000);
        }
        internal static CandidateObservation Read(CandidateRun run,List<CandidateCheck> checks,string id){
            var result=new CandidateObservation{Status=run.Status,ExitCode=run.ExitCode,Milliseconds=run.Milliseconds};
            string stdout=run.Output??"",stderr=run.Error??"";
            if(run.Status!="completed"){
                result.Output=SafeOutput((stderr+"\n"+stdout).Trim());return result;
            }
            result.Status="incomplete";
            string prefix="PD8|"+id+"|";
            string[] rows=stdout.Replace("\r\n","\n").Split('\n');
            result.Output="用例记录缺失、重复、顺序不符或含额外输出，未采信本版结果。";
            if(stderr.Length!=0){
                result.Output+="\n"+SafeOutput(stderr);return result;
            }
            if(checks.Count==0||rows.Length!=checks.Count+3||rows[rows.Length-1]!=""||
                rows[0]!=prefix+"start|"+checks.Count||rows[checks.Count+1]!=prefix+"done|"+checks.Count)return result;
            int errors=0,failed=0;var output=new StringBuilder();
            for(int i=0;i<checks.Count;i++){
                string marker=prefix+i+"|";string row=rows[i+1];
                if(!row.StartsWith(marker,StringComparison.Ordinal))return result;
                var fields=row.Substring(marker.Length).Split('|');
                if(fields.Length!=2||(fields[0]!="E"&&fields[0]!="V")||fields[1].Length>3072)return result;
                string value;
                try{
                    var bytes=Convert.FromBase64String(fields[1]);
                    if(Convert.ToBase64String(bytes)!=fields[1])return result;
                    value=Util.Utf.GetString(bytes);
                }catch(FormatException){return result;}
                catch(DecoderFallbackException){return result;}
                if(value.Length>512||Util.Sensitive(value)){
                    result.Output="结果超出上限或疑似包含敏感信息，未采信本版结果。";return result;
                }
                bool error=fields[0]=="E";
                bool ok=!error&&String.Equals(value,checks[i].Expected,StringComparison.Ordinal);
                if(error)errors++;else if(!ok)failed++;
                result.Values.Add(value);result.Errors.Add(error);
                output.AppendLine((error?"异常":ok?"通过":"失败")+" · "+checks[i].Name+"  →  "+value);
            }
            if(run.ExitCode!=(errors>0?2:failed>0?1:0)){
                result.Output="退出码与逐项结果不一致，未采信本版结果。";return result;
            }
            result.Status=errors>0?"exception":failed>0?"failed":"passed";
            result.Output=SafeOutput(output.ToString().TrimEnd());return result;
        }
        internal static void Compare(CandidateReport report,List<CandidateCheck> checks,CandidateObservation before,CandidateObservation after){
            report.BeforeStatus=before.Status;report.BeforeOutput=before.Output;report.BeforeExitCode=before.ExitCode;
            report.BeforeMilliseconds=before.Milliseconds;
            report.AfterStatus=after.Status;report.AfterOutput=after.Output;report.AfterExitCode=after.ExitCode;
            report.AfterMilliseconds=after.Milliseconds;
            report.Cases.Clear();
            for(int i=0;i<checks.Count;i++){
                var c=checks[i];
                bool left=before.Complete&&!before.Errors[i],right=after.Complete&&!after.Errors[i];
                var row=new CandidateCase{Name=c.Name,Input=c.Input,Expected=c.Expected,
                    Before=before.Complete?(left?"":"异常 · ")+before.Values[i]:"未验证",
                    After=after.Complete?(right?"":"异常 · ")+after.Values[i]:"未验证",
                    BeforePassed=left&&before.Values[i]==c.Expected,AfterPassed=right&&after.Values[i]==c.Expected};
                if(left&&right)row.Outcome=row.BeforePassed?(row.AfterPassed?"持续通过":"引入回归"):(row.AfterPassed?"修复":"原有失败");
                report.Cases.Add(row);
            }
            report.Passed=checks.Count>0&&after.Status=="passed"&&report.Cases.All(x=>x.AfterPassed&&x.Outcome!="未验证");
            report.Status=report.Passed?"passed":after.Status!="passed"&&after.Status!="unverified"?after.Status:
                before.Status=="passed"||before.Status=="failed"?"unverified":before.Status;
            if(report.Status=="passed"&&!report.Passed)report.Status="unverified";
            report.Summary=String.Join("  ·  ",new[]{"修复","引入回归","原有失败","持续通过","未验证"}
                .Select(label=>new{label,count=report.Cases.Count(c=>c.Outcome==label)})
                .Where(x=>x.count>0).Select(x=>x.label+" "+x.count));
        }
    }
}
