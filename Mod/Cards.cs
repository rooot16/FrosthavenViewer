using System;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using ScenarioRuleLibrary;

public sealed partial class Viewer {
    static CMonsterAbilityCard Current(CActor a){
        if(a.Type==CActor.EType.Player)return null;
        // Native getters resolve shared decks, including the non-elite variant.
        var monster=a.MonsterClass;
        if(monster==null)return null;
        if(Choosing)return monster.NextAbilityCard;
        return (a as CEnemyActor)?.OverrideRoundAbilityCard??monster.RoundAbilityCard??monster.NextAbilityCard;
    }
    static int Speed(CActor a){
        var locked=Get(a,"InitiativeLockedDuringRound");
        if(!Choosing&&locked!=null)return Convert.ToInt32(locked);
        if(a.Type==CActor.EType.Player){
            var card=Get(a.Class,"m_InitiativeAbilityCard");
            int value=N(card,"Initiative");
            return value>0?value:999;
        }
        return Convert.ToInt32(Current(a)?.GetMonsterCardYML?.Initiative??999);
    }
    static string ActionName(string name){
        switch(name){
            case "Attack":return "攻击";case "Move":return "移动";case "Heal":return "治疗";
            case "Retaliate":return "反击";case "Damage":return "直接伤害";case "Shield":return "护盾";
            case "Summon":return "召唤";case "Push":return "推";case "Pull":return "拉";
            case "Wound":return "流血";case "Poison":return "中毒";case "Stun":return "眩晕";
            case "Immobilize":return "定身";case "Disarm":return "缴械";case "Muddle":return "混乱";
            case "Strengthen":return "强化";case "Loot":return "拾取";default:return name;
        }
    }
    string Hero(object card){
        int id=N(card,"ID");
        string name=art?.HeroCardName(id)??S(Get(card,"m_AbilityCardYML"),"Name");
        return string.IsNullOrEmpty(name)?"牌名未读取":Title(name);
    }
    string Rest(CActor a){
        if(Yes(live,"FreeShortRest")||Yes(live,"FreeShortRestButMuddle"))return "免费短休";
        if(Yes(a,"UseTakenPileForShortRest")||Yes(a.Class,"m_ImprovedShortRest"))return "特殊短休";
        var discard=ListOf(a.Class,"m_DiscardedAbilityCards").ToList();
        if(discard.Count<2)return "弃牌不足两张";
        if(Yes(a.Class,"m_ExcludedCardsFromShortRest"))discard.RemoveAll(ListOf(a.Class,"m_ExcludedFromShortRestAbilityCards").Contains);
        var cards=discard.OrderBy(x=>N(x,"ID")).ToList();
        if(cards.Count<2)return cards.Count==1?Hero(cards[0]):"无可烧弃牌";
        var rng=Get(live,"m_ScenarioRNG");
        if(!(Get(rng,"SeedArray") is int[] seed)||seed.Length!=56)return "随机状态未读取";
        int i=N(rng,"inext"),j=N(rng,"inextp");
        int Next(int size){
            i=i%55+1;j=j%55+1;
            int x=seed[i]-seed[j];if(x==int.MaxValue)x--;if(x<0)x+=int.MaxValue;
            return (int)(x*(1.0/int.MaxValue)*size);
        }
        int first=Next(cards.Count),second=Next(cards.Count-1);
        return Hero(cards[first])+"    重选  "+Hero(cards[second>=first?second+1:second]);
    }
}
