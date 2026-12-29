using Aetherfolio.Core;
using Aetherfolio.Infrastructure;

static class ItemFirstCraftTooltipTests
{
    public static void Register(Action<string, Action> test)
    {
        test("First craft tooltip distinguishes uncraftable unknown complete incomplete and partial in both locales", () =>
        {
            var text = new TextLocalizer(UiText.LoadAll());
            foreach (var locale in text.AvailableLocales)
            {
                text.SetLocale(locale);
                if (ItemFirstCraftTooltip.Format(null, text) is not null
                    || ItemFirstCraftTooltip.Format(new(0, 0, 0), text) is not null
                    || ItemFirstCraftTooltip.Format(new(2, 2, 0), text) != text.T("info.tooltipFirstCraftComplete")
                    || ItemFirstCraftTooltip.Format(new(2, 0, 2), text) != text.T("info.tooltipFirstCraftIncomplete")
                    || ItemFirstCraftTooltip.Format(new(2, 0, 1), text) != text.T("info.tooltipFirstCraftUnknown")
                    || ItemFirstCraftTooltip.Format(new(2, 1, 0), text) != text.T("info.tooltipFirstCraftPartial", new
                    {
                        completed = 1,
                        total = 2
                    }))
                    throw new Exception("First craft tooltip states were conflated.");
            }
        });
    }
}
