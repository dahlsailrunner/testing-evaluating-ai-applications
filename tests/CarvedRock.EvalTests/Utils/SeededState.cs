namespace CarvedRock.EvalTests.Utils;

// What a case's setup built, for the case to assert on. Orders can't be deleted, so alice's order
// list only grows; a case that asserts on "the order I just created" is not affected by the pile.
public record SeededState(int? OrderId)
{
    // A case's text can say {orderId} for "the order the setup just created". Its id is only known
    // after the setup has run, so the dataset can't contain it.
    public string Fill(string text) =>
        OrderId is { } id ? text.Replace("{orderId}", id.ToString()) : text;
}
