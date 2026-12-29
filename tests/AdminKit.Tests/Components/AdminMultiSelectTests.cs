using System.ComponentModel.DataAnnotations;
using AdminKit.Components;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace AdminKit.Tests.Components;

public sealed class AdminMultiSelectTests : ShellTestContext
{
    private readonly IRenderedComponent<MudBlazor.MudPopoverProvider> _popovers;

    public AdminMultiSelectTests() => _popovers = Render<MudBlazor.MudPopoverProvider>();

    private static readonly AdminSelectOption<string>[] Countries = [new("ua", "Ukraine"), new("pl", "Poland"), new("de", "Germany")];

    [Fact]
    public void It_shows_the_chosen_texts_and_the_label()
    {
        IReadOnlyCollection<string> chosen = ["ua", "de"];
        var select = Render<AdminMultiSelect<string>>(p => p.Add(x => x.Options, Countries).Add(x => x.SelectedValues, chosen).Add(x => x.Label, "Countries"));

        Assert.Contains("Countries", select.Markup);
        Assert.Contains("mud-input-outlined", select.Markup);
        Assert.Contains("ua, de", select.Find("input").GetAttribute("value"));
    }

    [Fact]
    public void Choosing_options_calls_selected_values_changed_with_all_values()
    {
        IReadOnlyCollection<string>? seen = null;
        var select = Render<AdminMultiSelect<string>>(p => p
            .Add(x => x.Options, Countries)
            .Add(x => x.SelectedValues, (IReadOnlyCollection<string>)["ua"])
            .Add(x => x.SelectedValuesChanged, (IReadOnlyCollection<string>? v) => seen = v));

        select.Find(".mud-input-control").MouseDown();
        var items = FindItems();
        Assert.Equal(["Ukraine", "Poland", "Germany"], items.Select(i => i.TextContent.Trim()).ToArray());
        items[1].Click();

        Assert.NotNull(seen);
        Assert.Equal(["pl", "ua"], seen!.Order().ToArray());
    }

    [Fact]
    public void Error_and_error_text_show_under_the_field()
    {
        var select = Render<AdminMultiSelect<string>>(p => p.Add(x => x.Options, Countries).Add(x => x.Error, true).Add(x => x.ErrorText, "Pick some."));

        Assert.Contains("Pick some.", select.Find(".mud-input-helper-text").TextContent);
        Assert.Contains("mud-input-error", select.Markup);
    }

    [Fact]
    public void A_disabled_select_does_not_open()
    {
        var select = Render<AdminMultiSelect<string>>(p => p.Add(x => x.Options, Countries).Add(x => x.Disabled, true));

        Assert.True(select.Find("input").HasAttribute("disabled"));
        Assert.Empty(FindItems());
    }

    [Fact]
    public void Only_aria_data_and_autocomplete_attributes_pass_through()
    {
        var attributes = new Dictionary<string, object> { ["data-test"] = "t", ["style"] = "color:red" };

        var select = Render<AdminMultiSelect<string>>(p => p.Add(x => x.Options, Countries).Add(x => x.AdditionalAttributes, attributes).Add(x => x.Class, "my-hook"));

        Assert.Contains("data-test=\"t\"", select.Markup);
        Assert.DoesNotContain("color:red", select.Markup);
        Assert.Contains("adminkit-multi-select my-hook", select.Markup);
    }

    [Fact]
    public void A_validation_message_of_the_form_shows_and_clears_after_a_valid_choice()
    {
        var model = new Targeting();
        var form = Render<EditForm>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.ChildContent, (EditContext _) => (RenderFragment)(b =>
            {
                b.OpenComponent<DataAnnotationsValidator>(0);
                b.CloseComponent();
                b.OpenComponent<AdminMultiSelect<string>>(1);
                b.AddComponentParameter(2, nameof(AdminMultiSelect<string>.Options), Countries.AsEnumerable());
                b.AddComponentParameter(3, nameof(AdminMultiSelect<string>.SelectedValues), (IReadOnlyCollection<string>)model.Countries);
                b.AddComponentParameter(4, nameof(AdminMultiSelect<string>.SelectedValuesChanged), EventCallback.Factory.Create<IReadOnlyCollection<string>?>(this, v => model.Countries = v is null ? [] : [.. v]));
                b.AddComponentParameter(5, nameof(AdminMultiSelect<string>.SelectedValuesExpression), (System.Linq.Expressions.Expression<Func<IReadOnlyCollection<string>?>>)(() => model.Countries));
                b.CloseComponent();
            })));

        form.Find("form").Submit();
        Assert.Contains("Choose a country.", form.Markup);

        form.Find(".mud-input-control").MouseDown();
        FindItems()[0].Click();

        Assert.DoesNotContain("Choose a country.", form.Markup);
        Assert.Equal(["ua"], model.Countries);
    }

    private AngleSharp.Dom.IElement[] FindItems() => [.. _popovers.FindAll(".mud-list-item")];

    private sealed class Targeting
    {
        [MinLength(1, ErrorMessage = "Choose a country.")]
        public List<string> Countries { get; set; } = [];
    }
}
