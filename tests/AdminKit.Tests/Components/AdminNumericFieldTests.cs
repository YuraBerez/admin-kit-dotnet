using System.ComponentModel.DataAnnotations;
using AdminKit.Components;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace AdminKit.Tests.Components;

public sealed class AdminNumericFieldTests : ShellTestContext
{
    [Fact]
    public void It_shows_the_value_label_and_the_look()
    {
        var field = Render<AdminNumericField<decimal>>(p => p.Add(x => x.Value, 12.5m).Add(x => x.Label, "Traffic"));

        Assert.Equal("12.5", field.Find("input").GetAttribute("value"));
        Assert.Contains("Traffic", field.Markup);
        Assert.Contains("mud-input-outlined", field.Markup);
    }

    [Fact]
    public void A_change_calls_value_changed()
    {
        decimal seen = 0;
        var field = Render<AdminNumericField<decimal>>(p => p.Add(x => x.ValueChanged, (decimal v) => seen = v));

        field.Find("input").Change("7");

        Assert.Equal(7m, seen);
    }

    [Fact]
    public void A_value_after_the_change_is_visible_to_a_callback_after_the_bind()
    {
        // The pattern @bind-Value:after: the callback runs after the value is set.
        decimal value = 0;
        decimal seenInAfter = -1;
        var field = Render<AdminNumericField<decimal>>(p => p.Add(x => x.ValueChanged, (decimal v) => { value = v; seenInAfter = value; }));

        field.Find("input").Change("40");

        Assert.Equal(40m, seenInAfter);
    }

    [Fact]
    public void Min_and_max_limit_the_value()
    {
        decimal seen = 0;
        var field = Render<AdminNumericField<decimal>>(p => p.Add(x => x.Min, 0m).Add(x => x.Max, 100m).Add(x => x.ValueChanged, (decimal v) => seen = v));

        field.Find("input").Change("250");
        Assert.Equal(100m, seen);

        field.Find("input").Change("-5");
        Assert.Equal(0m, seen);
    }

    [Fact]
    public void Step_sets_the_change_of_the_spin_buttons()
    {
        decimal seen = 0;
        var field = Render<AdminNumericField<decimal>>(p => p.Add(x => x.Value, 10m).Add(x => x.Step, 5m).Add(x => x.ValueChanged, (decimal v) => seen = v));

        field.Find(".mud-input-numeric-spin button:first-child").Click();

        Assert.Equal(15m, seen);
    }

    [Fact]
    public void Spin_buttons_show_unless_hidden()
    {
        Assert.NotEmpty(Render<AdminNumericField<int>>().FindAll(".mud-input-numeric-spin"));
        Assert.Empty(Render<AdminNumericField<int>>(p => p.Add(x => x.HideSpinButtons, true)).FindAll(".mud-input-numeric-spin"));
    }

    [Fact]
    public void End_text_shows_at_the_end_of_the_field()
    {
        var field = Render<AdminNumericField<decimal>>(p => p.Add(x => x.EndText, "%"));

        Assert.Contains("mud-input-adornment-end", field.Markup);
        Assert.Equal("%", field.Find(".mud-input-adornment").TextContent.Trim());
    }

    [Fact]
    public void A_nullable_value_can_be_empty()
    {
        decimal? seen = 5;
        var field = Render<AdminNumericField<decimal?>>(p => p.Add(x => x.Value, 5m).Add(x => x.ValueChanged, (decimal? v) => seen = v));

        field.Find("input").Change(string.Empty);

        Assert.Null(seen);
    }

    [Fact]
    public void Error_text_and_disabled_state_show()
    {
        var field = Render<AdminNumericField<int>>(p => p.Add(x => x.Error, true).Add(x => x.ErrorText, "Bad.").Add(x => x.Disabled, true));

        Assert.Contains("Bad.", field.Find(".mud-input-helper-text").TextContent);
        Assert.True(field.Find("input").HasAttribute("disabled"));
    }

    [Fact]
    public void Only_aria_data_and_autocomplete_attributes_pass_through()
    {
        var attributes = new Dictionary<string, object> { ["aria-label"] = "x", ["data-test"] = "t", ["autocomplete"] = "off", ["style"] = "color:red" };

        var field = Render<AdminNumericField<int>>(p => p.Add(x => x.AdditionalAttributes, attributes).Add(x => x.Class, "my-hook"));

        Assert.Contains("data-test=\"t\"", field.Markup);
        Assert.Contains("autocomplete=\"off\"", field.Markup);
        Assert.DoesNotContain("color:red", field.Markup);
        Assert.Contains("adminkit-numeric-field my-hook", field.Markup);
    }

    [Fact]
    public void A_validation_message_of_the_form_shows_under_the_field()
    {
        var model = new Weight { Percent = 0 };
        var form = Render<EditForm>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.ChildContent, (EditContext _) => (RenderFragment)(b =>
            {
                b.OpenComponent<DataAnnotationsValidator>(0);
                b.CloseComponent();
                b.OpenComponent<AdminNumericField<decimal>>(1);
                b.AddComponentParameter(2, nameof(AdminNumericField<decimal>.Value), model.Percent);
                b.AddComponentParameter(3, nameof(AdminNumericField<decimal>.ValueChanged), EventCallback.Factory.Create<decimal>(this, v => model.Percent = v));
                b.AddComponentParameter(4, nameof(AdminNumericField<decimal>.ValueExpression), (System.Linq.Expressions.Expression<Func<decimal>>)(() => model.Percent));
                b.CloseComponent();
            })));

        form.Find("form").Submit();

        Assert.Contains("Percent must be above 0.", form.Markup);
    }

    private sealed class Weight
    {
        [Range(1, 100, ErrorMessage = "Percent must be above 0.")]
        public decimal Percent { get; set; }
    }
}
