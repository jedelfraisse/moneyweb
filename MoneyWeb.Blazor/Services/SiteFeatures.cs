namespace MoneyWeb.Blazor.Services;

/// <summary>One main area of MoneyWeb: its page, a Bootstrap icon, and the one-line summary shown on the home page and
/// in Quick links. Help/whats-new.md opens each area's paragraph with the same sentence — keep them in step.</summary>
public record SiteFeature(string Name, string Href, string Icon, string Summary);

public static class SiteFeatures
{
    /// <summary>What MoneyWeb is, in a few sentences: the Help page box and the home page say exactly this.</summary>
    public const string WhatItIs =
        "MoneyWeb plans the money you haven't spent yet. Instead of only tracking where money went, it looks ahead: " +
        "every bill, debt payment and savings goal is split between your income sources, so each check you get has a job, " +
        "and you can see how much is really safe to spend without coming up short. It's built to help you stop living " +
        "paycheck to paycheck and get out of debt.";

    public static readonly IReadOnlyList<SiteFeature> Main =
    [
        new("Bank accounts", "/bank-accounts", "bi-bank",
            "See where each account's balance is headed, day by day, with everything coming in and going out."),
        new("Income", "/income", "bi-cash-stack",
            "Add each income source and how often it pays: paychecks, side work, even a yearly bonus."),
        new("Plan", "/plan", "bi-calendar2-check",
            "Split your bills, debts and savings between your income sources, so every check has a job and you know what's safe to spend."),
        new("Bills", "/bills", "bi-receipt",
            "Keep recurring and one-off bills in one place, paid from an account or a card, and choose which income pays each."),
        new("Debts", "/debts", "bi-graph-down-arrow",
            "Pay off cards and loans with a plan: when one is paid off, its payment rolls to the next."),
        new("Sinking funds", "/sinking-funds", "bi-piggy-bank",
            "Save a little at a time for costs that come once a year or less, like car insurance or holidays."),
        new("Loans", "/loans", "bi-people",
            "Keep track of money you've lent, with repayments and interest."),
    ];
}
