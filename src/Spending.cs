using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PairDesk {
    public sealed class DayAmount {
        public string Day="";
        public decimal Spent,Held;
    }
    public sealed class DailyLedger {
        public DayAmount Cny=new DayAmount(),Usd=new DayAmount();
    }
    internal sealed class Reservation {
        public DayAmount Account;
        public string Day;
        public decimal Amount;
    }
    public partial class Controller {
        DailyLedger ledger;
        const string LedgerName="daily-usage.json";
        public DayAmount BudgetFor(string currency){
            if(Owner.ledger==null)Owner.ledger=Store.Load<DailyLedger>(LedgerName)??new DailyLedger();
            var ledger=Owner.ledger;
            var current=currency=="USD"?ledger.Usd:ledger.Cny;
            string today=DateTime.Now.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if(current.Day!=today){current.Day=today;current.Spent=0;current.Held=0;}
            return current;
        }
        public decimal? DailyLimit(string currency){
            return currency=="USD"?Settings.DailyUsd:Settings.DailyCny;
        }
        public static decimal? Estimate(Agent a,string system,string prompt,int level){
            if(a.Cli||!a.InputPrice.HasValue||!a.OutputPrice.HasValue)return null;
            int allowance=Util.Utf.GetByteCount(system)+Util.Utf.GetByteCount(prompt)+1024;
            return (allowance*a.InputPrice.Value+Clients.Budgets[level]*a.OutputPrice.Value)/1000000m;
        }
        // All workspace requests are admitted on the UI dispatcher before awaiting I/O.
        // Save the reservation first so a process exit cannot silently reset the limit.
        Reservation Reserve(Agent a,string system,string prompt,int level){
            if(a.Cli)return null;
            var limit=DailyLimit(a.Currency);
            var estimate=Estimate(a,system,prompt,level);
            if(limit.HasValue){
                Util.Require(limit.Value>0,"每日 "+a.Currency+" 预算为 0，已经暂停该币种的 API 调用。");
                Util.Require(estimate.HasValue,"已设置每日预算，请先在助手设置中补齐 "+a.Name+" 的输入和输出单价。");
            }
            if(!estimate.HasValue)return null;
            var account=BudgetFor(a.Currency);
            decimal hold=limit.HasValue?estimate.Value:0;
            if(limit.HasValue){
                decimal remaining=limit.Value-account.Spent-account.Held;
                Util.Require(remaining>=hold,"每日 "+a.Currency+" 预算不足。剩余 "+Math.Max(0,remaining).ToString("0.########")+"，本次需预留 "+
                    hold.ToString("0.########")+"。可降低档位、减少材料或调整设置。");
                account.Held+=hold;
                try{Store.Save(LedgerName,Owner.ledger);}catch{account.Held-=hold;throw;}
            }
            return new Reservation{Account=account,Day=account.Day,Amount=hold};
        }
        void Settle(Reservation reservation,decimal? cost){
            if(reservation==null||!cost.HasValue||reservation.Account.Day!=reservation.Day)return;
            reservation.Account.Held-=reservation.Amount;
            reservation.Account.Spent+=cost.Value;
            Store.Save(LedgerName,Owner.ledger);
        }
        public async Task<Answer> TestConnection(Agent agent,CancellationToken ct){
            const string system="你是连接测试助手。只返回简短中文，不使用工具。",prompt="请回复：连接成功。";
            agent.Validate(true);ct.ThrowIfCancellationRequested();
            var hold=Reserve(agent,system,prompt,0);
            var answer=await Clients.Send(agent,system,prompt,0,60,ct);
            var entry=new UsageEntry();entry.Account(agent,answer);Settle(hold,entry.Cost);
            return answer;
        }
    }
    public partial class MainWindow {
        internal string DayStatus(string currency){
            var account=C.BudgetFor(currency);var limit=C.DailyLimit(currency);
            return currency+"    已估算 "+account.Spent.ToString("0.########")+"   ·   预留 "+account.Held.ToString("0.########")+
                "   ·   "+(limit.HasValue?"每日上限 "+PriceText(limit):"未设上限");
        }
    }
}
