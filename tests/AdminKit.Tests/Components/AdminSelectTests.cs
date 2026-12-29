using AdminKit.Components;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace AdminKit.Tests.Components;

public sealed class AdminSelectTests : ShellTestContext
{
    private readonly IRenderedComponent<MudBlazor.MudPopoverProvider> _popovers;

    public AdminSelectTests() => _popovers = Render<MudBlazor.MudPopoverProvider>();

    private static readonly AdminSelectOption<int>[] Sizes = [new(10, "Ten"), new(25, "Twenty five"), new(50, "Fifty")];

    [Fact]
    public void It_shows_the_text_of_the_chosen_option_and_the_label()
    {
        var select = Render<AdminSelect<int>>(p => p.Add(x => x.Options, Sizes).Add(x => x.Value, 25).Add(x => x.Label, "Rows"));

        Assert.Contains("Rows", select.Markup);
        Assert.Contains("mud-input-outlined", select.Markup);
        Assert.Equal("25", select.Find("input").GetAttribute("value"));
    }

    [Fact]
    public void Choosing_an_option_calls_value_changed()
    {
        var seen = 0;
        var select = Render<AdminSelect<int>>(p => p.Add(x => x.Options, Sizes).Add(x => x.Value, 10).Add(x => x.ValueChanged, (int v) => seen = v));

        select.Find(".mud-input-control").MouseDown();
        var items = FindItems();
        Assert.Equal(["Ten", "Twenty five", "Fifty"], items.Select(i => i.TextContent.Trim()).ToArray());
        items[2].Click();

        Assert.Equal(50, seen);
    }

    [Fact]
    public void A_nullable_value_can_choose_the_empty_option()
    {
        AdminSelectOption<int?>[] options = [new(null, "All"), new(1, "One")];
        int? seen = 1;
        var select = Render<AdminSelect<int?>>(p => p.Add(x => x.Options, options).Add(x => x.Value, 1).Add(x => x.ValueChanged, (int? v) => seen = v));

        select.Find(".mud-input-control").MouseDown();
        FindItems()[0].Click();

        Assert.Null(seen);
    }

    [Fact]
    public void Error_and_error_text_show_under_the_field()
    {
        var select = Render<AdminSelect<int>>(p => p.Add(x => x.Options, Sizes).Add(x => x.Error, true).Add(x => x.ErrorText, "Pick one.").Add(x => x.HelperText, "Help"));

        Assert.Contains("Pick one.", select.Find(".mud-input-helper-text").TextContent);
        Assert.Contains("mud-input-error", select.Markup);
    }

    [Fact]
    public void A_disabled_select_does_not_open()
    {
        var select = Render<AdminSelect<int>>(p => p.Add(x => x.Options, Sizes).Add(x => x.Disabled, true));

        Assert.Contains("mud-disabled", select.Markup);
        Assert.True(select.Find("input").HasAttribute("disabled"));
        Assert.Empty(FindItems());
    }

    [Fact]
    public void Only_aria_and_data_attributes_pass_through()
    {
        var attributes = new Dictionary<string, object> { ["aria-label"] = "Rows", ["data-test"] = "t", ["style"] = "color:red" };

        var select = Render<AdminSelect<int>>(p => p.Add(x => x.Options, Sizes).Add(x => x.AdditionalAttributes, attributes).Add(x => x.Class, "my-hook"));

        Assert.Contains("data-test=\"t\"", select.Markup);
        Assert.DoesNotContain("color:red", select.Markup);
        Assert.Contains("my-hook", select.Markup);
    }

    [Fact]
    public void A_validation_message_of_the_form_shows_under_the_field()
    {
        var model = new Choice();
        var form = Render<EditForm>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.ChildContent, (EditContext _) => (RenderFragment)(b =>
            {
                b.OpenComponent<DataAnnotationsValidator>(0);
                b.CloseComponent();
                b.OpenComponent<AdminSelect<int>>(1);
                b.AddComponentParameter(2, nameof(AdminSelect<int>.Options), Sizes.AsEnumerable());
                b.AddComponentParameter(3, nameof(AdminSelect<int>.Value), model.Size);
                b.AddComponentParameter(4, nameof(AdminSelect<int>.ValueChanged), EventCallback.Factory.Create<int>(this, v => model.Size = v));
                b.AddComponentParameter(5, nameof(AdminSelect<int>.ValueExpression), (System.Linq.Expressions.Expression<Func<int>>)(() => model.Size));
                b.CloseComponent();
            })));

        form.Find("form").Submit();

        Assert.Contains("Choose a size.", form.Markup);
    }

    private AngleSharp.Dom.IElement[] FindItems() => [.. _popovers.FindAll(".mud-list-item")];

    private sealed class Choice
    {
        [System.ComponentModel.DataAnnotations.Range(1, int.MaxValue, ErrorMessage = "Choose a size.")]
        public int Size { get; set; }
    }
}
