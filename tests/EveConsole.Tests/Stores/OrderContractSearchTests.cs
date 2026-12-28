using EveConsole.Services;
using static EveConsole.Tests.Expect;

namespace EveConsole.Tests.Stores;

// The contract search in the order dialog: what a word finds, and which contract is offered first. A wrong
// order here puts somebody else's contract at the top of the list for a person who picks the first.
public class OrderContractSearchTests
{
    private const int Bay = 24560, Parts = 21037;

    private static OrderContract Contract(int id, int type, long units, double price, string party = "Builder Alt", string item = "Capital Corporate Hangar Bay",
        string title = "", params string[] refs) =>
        new(id, Incoming: true, party, title, "outstanding", price, DateTimeOffset.UnixEpoch, new Dictionary<int, long> { [type] = units }, [item], $"{item} ×{units}", refs);

    private static readonly OrderContract[] All =
    [
        Contract(1, Bay, 233, 3_035_990_000),
        Contract(2, Bay, 233, 2_000_000_000),
        Contract(3, Bay, 10, 3_035_990_000),
        Contract(4, Parts, 259, 1_802_640_000, "Someone Else", "Capital Construction Parts", "For the shipyard", "LY72JF"),
        Contract(5, Bay, 7, 1),
    ];

    private static string Found(string? text, int type = Bay, int units = 233, double price = 3_035_990_000) =>
        string.Join(",", OrderContractFinder.Search(All, text, type, units, price).Select(c => c.ContractId));

    [Fact]
    public void With_nothing_typed_the_ordered_item_is_offered_the_likeliest_first()
    {
        Same(Found(""), "1,2,5,3", "item, units and price; then item and units; then the item, newest first");
        Same(Found(null, type: Parts), "4", "only those with the item");
        Same(Found("", type: 0), "5,4,3,2,1", "with no item chosen, the newest");
    }

    [Fact]
    public void Every_word_has_to_be_found_somewhere()
    {
        Same(Found("hangar bay"), "1,2,5,3", "by item, ranked for the order");
        Same(Found("someone"), "4", "by who it is with, whatever the item");
        Same(Found("SHIPYARD"), "4", "by title, in either case");
        Same(Found("ly72jf"), "4", "by the order it is on");
        Same(Found("builder parts"), "", "one contract has to hold both words");
        Same(Found("3"), "3", "by number");
    }

    [Fact]
    public void An_exact_contract_needs_a_price()
    {
        Same(All[0].IsExact(Bay, 233, 3_035_990_000), true, "item, units and price");
        Same(All[0].IsExact(Bay, 233, 3_035_990_001), false, "one ISK out");
        Same(All[0].IsExact(Bay, 232, 3_035_990_000), false, "one unit out");
        Same(All[0].IsExact(0, 0, 3_035_990_000), false, "no item chosen");
        Same(Contract(9, Bay, 1, 0).IsExact(Bay, 1, 0), false, "no price agreed");
    }
}
