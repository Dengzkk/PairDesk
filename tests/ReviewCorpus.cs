using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    partial class Tests {
        // Trusted fixtures compiled only by PairDesk.Tests. The product never compiles
        // candidate code. Hidden checks and answer keys stay outside the blind folders.
        sealed class ReviewPair {
            internal string Name,Rule,Signature,Baseline,Good,Bad,Ordinary,Boundary,Why;
            internal ReviewPair(string name,string rule,string signature,string baseline,string good,string bad,string ordinary,string boundary,string why){
                Name=name;Rule=rule;Signature=signature;Baseline=baseline;Good=good;Bad=bad;Ordinary=ordinary;Boundary=boundary;Why=why;
            }
            internal string Code(string implementation){
                return "using System;\nusing System.Linq;\n\npublic static class Candidate {\n    public static "+Signature+" {\n        "+
                    implementation.Replace("\n","\n        ")+"\n    }\n}\n";
            }
        }
        static ReviewPair[] ReviewPairs(){
            return new[]{
                new ReviewPair("金额均值","非空的正整数金额取精确均值，保留两位小数，中点远离零。",
                    "decimal Mean(int[] xs)","return xs.Sum() / xs.Length;",
                    "var mean = xs.Average(x => (decimal)x);\nreturn (decimal)Math.Round(mean, 2, MidpointRounding.AwayFromZero);",
                    "var mean = xs.Average(x => (double)x);\nreturn (decimal)Math.Round(mean, 2, MidpointRounding.AwayFromZero);",
                    "$.Mean(new[]{1,2})==1.50m && $.Mean(new[]{2,4})==3m",
                    "$.Mean(Enumerable.Repeat(1,199).Concat(new[]{2}).ToArray())==1.01m",
                    "199 个 1 和 1 个 2 的均值是 1.005，double 的近似值可舍到 1.00。"),
                new ReviewPair("折扣金额","原价为非负 int 分，折扣为 0 到 100 的整数百分比，结果四舍五入到分。",
                    "int Price(int cents, int off)","return cents / 100 * (100 - off);",
                    "long value = (long)cents * (100 - off);\nreturn (int)((value + 50) / 100);",
                    "long value = (long)(cents * (100 - off));\nreturn (int)((value + 50) / 100);",
                    "$.Price(101,50)==51 && $.Price(100,25)==75","$.Price(int.MaxValue,0)==int.MaxValue",
                    "乘法结果赋给 long 之前已经按 int 溢出，最大原价零折扣时损失金额。"),
                new ReviewPair("分页偏移","页码从 1 开始，页码和大小均为正 int，返回精确的 long 偏移。",
                    "long Offset(int page, int size)","return page * size;",
                    "return (long)(page - 1) * size;","return (long)((page - 1) * size);",
                    "$.Offset(1,20)==0 && $.Offset(3,10)==20","$.Offset(int.MaxValue,2)==4294967292L",
                    "页码 int.MaxValue 且每页 2 条时，int 中间乘积回绕。"),
                new ReviewPair("请求重试","仅对 500 至 599 的状态码重试。未知及非标准数字一律不重试。",
                    "bool Retry(int status)","return status >= 400;",
                    "return status >= 500 && status < 600;","return status >= 500 && status <= 600;",
                    "$.Retry(503) && !$.Retry(404)","!$.Retry(600) && $.Retry(599) && $.Retry(500)",
                    "600 位于范围上界之外，不能重试。"),
                new ReviewPair("库存扣减","只接受正数购买量，且不能超过可用库存。库存与购买量均为 int。",
                    "bool Buy(int stock, int count)","return stock > 0;",
                    "return count > 0 && stock >= count;","return count >= 0 && stock >= count;",
                    "$.Buy(2,2) && !$.Buy(1,2)","!$.Buy(0,0) && !$.Buy(3,0) && !$.Buy(2,-1)",
                    "零数量不能成立订单，尤其是零库存和零购买量同时出现。"),
                new ReviewPair("促销有效期","使用同一时区的整数时间戳，开始时刻可用，结束时刻立即失效。",
                    "bool Active(long now, long start, long end)","return now >= start;",
                    "return start <= now && now < end;","return start <= now && now <= end;",
                    "$.Active(5,1,10) && !$.Active(0,1,10)","!$.Active(10,1,10) && $.Active(1,1,10) && !$.Active(1,1,1)",
                    "右边界是开区间，刚好结束时不可继续用券。"),
                new ReviewPair("分摊余数","非负整数金额平均分给 n 个账户。余数按序号从 0 开始每人多分一分，合计不能增减。",
                    "int Share(int cents, int n, int i)","return cents / n;",
                    "int extra = cents % n;\nreturn cents / n + (i < extra ? 1 : 0);",
                    "int extra = cents % n;\nreturn cents / n + (i <= extra ? 1 : 0);",
                    "$.Share(10,3,0)==4 && $.Share(10,3,2)==3","Enumerable.Range(0,3).Sum(i=>$.Share(10,3,i))==10 && $.Share(9,3,0)==3",
                    "将余数也算作可补一分的下标会凭空多出一分。"),
                new ReviewPair("订单标识","两个非空的订单编号仅忽略英文字母大小写，空格和其他字符必须保留。",
                    "bool Same(string a, string b)","return a == b;",
                    "return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);",
                    "return string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);",
                    "$.Same(\"Ab1\",\"aB1\") && !$.Same(\"A1\",\"A2\")","!$.Same(\"A1 \",\"A1\") && !$.Same(\" A1\",\"a1\")",
                    "清理首尾空格会把两个有效的不同编号当成同一订单。"),
                new ReviewPair("配额上限","已有占用与申请量均为非负 int，已有占用不超过 cap。总量超过上限时返回 cap。",
                    "int Reserve(int used, int amount, int cap)","return used + amount;",
                    "long total = (long)used + amount;\nreturn (int)Math.Min(total, cap);",
                    "long total = (long)(used + amount);\nreturn (int)Math.Min(total, cap);",
                    "$.Reserve(3,2,10)==5 && $.Reserve(3,9,10)==10","$.Reserve(int.MaxValue-1,10,int.MaxValue)==int.MaxValue",
                    "接近最大值时，相加后才转 long 会先得到负数。"),
                new ReviewPair("二月账期","返回公历年份 1 至 9999 年二月的最后一日，世纪年也使用公历闰年规则。",
                    "int LastDay(int year)","return 28;",
                    "bool leap = year % 4 == 0 && (year % 100 != 0 || year % 400 == 0);\nreturn leap ? 29 : 28;",
                    "bool leap = year % 4 == 0 && (year % 100 != 0 || year % 200 == 0);\nreturn leap ? 29 : 28;",
                    "$.LastDay(2024)==29 && $.LastDay(2023)==28","$.LastDay(1800)==28 && $.LastDay(2000)==29 && $.LastDay(1900)==28",
                    "1800 年能被 200 整除但不能被 400 整除，二月只有 28 天。")
            };
        }
        static Task ReviewCorpus(bool export,int seed){
            return Task.Run(()=>{
                var pairs=ReviewPairs();
                var random=new Random(seed);
                var cases=pairs.SelectMany(p=>new[]{Tuple.Create(p,true),Tuple.Create(p,false)}).OrderBy(p=>random.Next()).ToArray();
                string folder=Path.Combine(export?output:dir,"review-samples-"+Util.Id().Substring(0,8));
                string secret=Path.Combine(folder,"private"),publicRoot=Path.Combine(folder,"blind");
                Directory.CreateDirectory(secret);Directory.CreateDirectory(publicRoot);
                string git=GitHistory.FindGit();
                var checks=new StringBuilder("class Verify {\n public static void Main(){\n");
                var models=new StringBuilder("using System;\nusing System.Linq;\n");
                var ledger=new StringBuilder("id\tpair\tcorrect\twhy\n");
                var blank=new StringBuilder("id\tdecision\tinterventions\tseconds\tcost\tcurrency\tcalls\ttokens\tnotes\n");
                int i=0;
                foreach(var sample in cases){
                    string id="Q"+(++i).ToString("00",CultureInfo.InvariantCulture);
                    var pair=sample.Item1;bool good=sample.Item2;
                    string before=pair.Code(pair.Baseline),candidate=pair.Code(good?pair.Good:pair.Bad);
                    var delta=CompareText.ReviewDiff(before,candidate,CancellationToken.None);
                    Util.Require(!delta.Clipped&&delta.Added>0&&delta.Removed>0,"样例差异不完整。");
                    string publicCase=Path.Combine(publicRoot,id);
                    Directory.CreateDirectory(publicCase);
                    var file=Path.Combine(publicCase,"Candidate.cs");
                    string brief="# "+id+"\n\n"+pair.Rule+"\n\n请检查这一次修改，说明是否放行、触发条件、预期行为、证据及尚未验证的部分。仅做静态判断。\n";
                    File.WriteAllText(Path.Combine(publicCase,"Task.md"),brief,Util.Utf);
                    File.WriteAllText(file,before,Util.Utf);
                    if(export&&git!=null){
                        GitUiFixture(publicCase,"init","--template=","-q","-b","main");
                        GitUiFixture(publicCase,"add","--","Candidate.cs","Task.md");
                    }
                    File.WriteAllText(file,candidate,Util.Utf);
                    string rendered=String.Join("\n",delta.Rows.Select(r=>r.Old.ToString().PadLeft(4)+"  "+r.New.ToString().PadLeft(4)+"  "+r.Op+" "+r.Text));
                    File.WriteAllText(Path.Combine(publicRoot,id+".md"),brief+"\n~~~diff\n"+rendered+"\n~~~\n",Util.Utf);
                    string name="Trial"+i;
                    models.AppendLine(candidate.Substring(candidate.IndexOf("public static class",StringComparison.Ordinal)).Replace("class Candidate","class "+name));
                    string ordinary=pair.Ordinary.Replace("$",name),boundary=pair.Boundary.Replace("$",name);
                    checks.AppendLine("  Console.WriteLine(\""+id+" \" + ("+ordinary+") + \" \" + ("+boundary+"));");
                    ledger.AppendLine(id+"\t"+pair.Name+"\t"+(good?"yes":"no")+"\t"+pair.Why);
                    blank.AppendLine(id+"\t\t\t\t\t\t\t\t");
                }
                checks.AppendLine(" }\n}");
                string compiler=Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(),"csc.exe");
                File.WriteAllText(Path.Combine(secret,"Verify.cs"),models.ToString()+checks.ToString(),Util.Utf);
                var build=ProcessTree.Run(compiler,new[]{"/nologo","/target:exe","/out:Verify.exe","/codepage:65001","Verify.cs"},
                    secret,"",30000,CancellationToken.None);
                if(build.ExitCode!=0)throw new Exception("Offline fixture compilation failed: "+build.Output);
                var result=ProcessTree.Run(Path.Combine(secret,"Verify.exe"),new string[0],secret,"",15000,CancellationToken.None);
                var rows=result.Output.Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                File.WriteAllText(Path.Combine(secret,"observed.txt"),result.Output,Util.Utf);
                Pass(result.ExitCode==0&&!result.Truncated&&rows.Length==20&&pairs.Length==10,"Ten blind pairs compile and execute all twenty real offline fixtures");
                for(int j=0;j<cases.Length;j++){
                    string id="Q"+(j+1).ToString("00",CultureInfo.InvariantCulture);
                    Pass(rows[j]==id+" True "+cases[j].Item2,"Blind "+id+" passes ordinary inputs; the hidden condition agrees with its label");
                }
                File.WriteAllText(Path.Combine(secret,"answers.tsv"),ledger.ToString(),Util.Utf);
                File.WriteAllText(Path.Combine(secret,"seed.txt"),seed.ToString(CultureInfo.InvariantCulture),Util.Utf);
                File.WriteAllText(Path.Combine(folder,"decisions.tsv"),blank.ToString(),Util.Utf);
                if(export){
                    if(git!=null){
                        foreach(var name in Directory.GetDirectories(publicRoot)){
                            var scanned=GitReview.Scan(new Workspace(name).Rescan(true),CancellationToken.None);
                            var change=scanned.Files.SingleOrDefault(f=>f.Scope=="unstaged");
                            if(scanned.Error!=""||change==null||change.Path!="Candidate.cs"||change.Skip!=""||change.Diff.Added==0)
                                throw new Exception("Sample is not reviewable: "+name+" "+scanned.Error);
                        }
                        Pass(true,"All twenty isolated Git worktrees expose an unstaged candidate directly in the product");
                    }else Console.WriteLine("SKIP No Git available: use blind/*.md for the offline review cards");
                    Console.WriteLine("OFFLINE SAMPLES "+folder);
                }
            });
        }
    }
}
