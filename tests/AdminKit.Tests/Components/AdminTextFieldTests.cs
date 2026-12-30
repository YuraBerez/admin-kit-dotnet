using System.ComponentModel.DataAnnotations;
using AdminKit.Components;
using AdminKit.Tests.Shell;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace AdminKit.Tests.Components;

public sealed class AdminTextFieldTests : ShellTestContext
{
    [Fact]
    public void It_shows_the_value_label_and_helper_text()
    {
        var field = Render<AdminTextField>(p => p.Add(x => x.Value, "abc").Add(x => x.Label, "Name").Add(x => x.HelperText, "Your name"));

        Assert.Equal("abc", field.Find("input").GetAttribute("value"));
        Assert.Contains("Name", field.Markup);
        Assert.Contains("Your name", field.Find(".mud-input-helper-text").TextContent);
        Assert.Contains("mud-input-outlined", field.Markup);
    }

    [Fact]
    public void A_change_calls_value_changed()
    {
        string? seen = null;
        var field = Render<AdminTextField>(p => p.Add(x => x.ValueChanged, (string? v) => seen = v));

        field.Find("input").Change("new text");

        Assert.Equal("new text", seen);
    }

    [Fact]
    public void Immediate_reports_each_input()
    {
        string? seen = null;
        var field = Render<AdminTextField>(p => p.Add(x => x.Immediate, true).Add(x => x.ValueChanged, (string? v) => seen = v));

        field.Find("input").Input("ab");

        Assert.Equal("ab", seen);
    }

    [Fact]
    public void Error_and_error_text_show_under_the_field()
    {
        var field = Render<AdminTextField>(p => p.Add(x => x.Error, true).Add(x => x.ErrorText, "Required."));

        Assert.Contains("Required.", field.Find(".mud-input-helper-text").TextContent);
        Assert.Contains("mud-input-error", field.Markup);
    }

    [Fact]
    public void A_disabled_field_is_disabled_and_a_read_only_field_is_read_only()
    {
        Assert.True(Render<AdminTextField>(p => p.Add(x => x.Disabled, true)).Find("input").HasAttribute("disabled"));
        Assert.True(Render<AdminTextField>(p => p.Add(x => x.ReadOnly, true)).Find("input").HasAttribute("readonly"));
    }

    [Fact]
    public void Max_length_and_input_kind_reach_the_input()
    {
        var input = Render<AdminTextField>(p => p.Add(x => x.MaxLength, 12).Add(x => x.Kind, AdminTextInputKind.Email)).Find("input");

        Assert.Equal("12", input.GetAttribute("maxlength"));
        Assert.Equal("email", input.GetAttribute("type"));
    }

    [Fact]
    public void Without_max_length_the_input_has_no_limit_of_zero()
    {
        var input = Render<AdminTextField>().Find("input");

        // maxlength="0" would stop a browser from accepting any typed character.
        Assert.NotEqual("0", input.GetAttribute("maxlength"));
        Assert.Equal(MudDefaultMaxLength(), int.Parse(input.GetAttribute("maxlength")!, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public void Without_max_length_a_text_area_has_no_limit_of_zero()
    {
        var area = Render<AdminTextField>(p => p.Add(x => x.Lines, 3)).Find("textarea");

        Assert.NotEqual("0", area.GetAttribute("maxlength"));
    }

    [Fact]
    public void A_max_length_sets_the_maxlength_attribute()
    {
        Assert.Equal("50", Render<AdminTextField>(p => p.Add(x => x.MaxLength, 50)).Find("input").GetAttribute("maxlength"));
    }

    [Fact]
    public void A_negative_max_length_is_no_limit()
    {
        Assert.Equal(MudDefaultMaxLength().ToString(System.Globalization.CultureInfo.InvariantCulture),
            Render<AdminTextField>(p => p.Add(x => x.MaxLength, -1)).Find("input").GetAttribute("maxlength"));
    }

    private static int MudDefaultMaxLength() => new MudBlazor.MudTextField<string>().MaxLength;

    [Fact]
    public void Lines_make_a_text_area()
    {
        Assert.NotNull(Render<AdminTextField>(p => p.Add(x => x.Lines, 3)).Find("textarea"));
    }

    [Fact]
    public void Auto_grow_with_lines_sizes_the_text_area_to_the_text()
    {
        var area = Render<AdminTextField>(p => p.Add(x => x.Lines, 3).Add(x => x.AutoGrow, true).Add(x => x.MaxLines, 8).Add(x => x.Value, "a\nb")).Find("textarea");

        Assert.Equal("3", area.GetAttribute("rows"));
        var fixedArea = Render<AdminTextField>(p => p.Add(x => x.Lines, 3)).Find("textarea");
        Assert.NotEqual(fixedArea.OuterHtml, area.OuterHtml);
    }

    [Fact]
    public void End_text_shows_at_the_end_of_the_field()
    {
        var field = Render<AdminTextField>(p => p.Add(x => x.EndText, "kg"));

        Assert.Contains("mud-input-adornment-end", field.Markup);
        Assert.Contains("kg", field.Find(".mud-input-adornment").TextContent);
    }

    [Fact]
    public void Autocomplete_passes_through_but_other_attributes_do_not()
    {
        var attributes = new Dictionary<string, object> { ["autocomplete"] = "current-password", ["autofocus"] = "x" };

        var input = Render<AdminTextField>(p => p.Add(x => x.Kind, AdminTextInputKind.Password).Add(x => x.AdditionalAttributes, attributes)).Find("input");

        Assert.Equal("current-password", input.GetAttribute("autocomplete"));
        Assert.Null(input.GetAttribute("autofocus"));
    }

    [Fact]
    public void A_one_time_code_is_plain_text_with_a_numeric_keyboard_and_the_one_time_code_hint()
    {
        var input = Render<AdminTextField>(p => p.Add(x => x.Kind, AdminTextInputKind.OneTimeCode)).Find("input");

        Assert.Equal("text", input.GetAttribute("type"));
        Assert.Equal("numeric", input.GetAttribute("inputmode"));
        Assert.Equal("one-time-code", input.GetAttribute("autocomplete"));
    }

    [Fact]
    public void An_autocomplete_attribute_wins_over_the_one_time_code_hint_and_other_kinds_get_no_hint()
    {
        var attributes = new Dictionary<string, object> { ["autocomplete"] = "off", ["data-test"] = "t" };

        var code = Render<AdminTextField>(p => p.Add(x => x.Kind, AdminTextInputKind.OneTimeCode).Add(x => x.AdditionalAttributes, attributes)).Find("input");
        var text = Render<AdminTextField>().Find("input");

        Assert.Equal("off", code.GetAttribute("autocomplete"));
        Assert.Equal("t", code.GetAttribute("data-test"));
        Assert.Null(text.GetAttribute("autocomplete"));
        Assert.Equal("text", text.GetAttribute("inputmode"));
    }

    [Fact]
    public async Task FocusAsync_moves_the_focus_to_the_input()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        var field = Render<AdminTextField>(p => p.Add(x => x.Label, "Code"));

        await field.InvokeAsync(() => field.Instance.FocusAsync().AsTask());

        Assert.Contains(JSInterop.Invocations, i => i.Identifier.Contains("focus", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FocusAsync_before_the_first_render_does_nothing()
    {
        await new AdminTextField().FocusAsync();
    }

    [Fact]
    public void Only_aria_and_data_attributes_pass_through()
    {
        var attributes = new Dictionary<string, object> { ["aria-describedby"] = "x", ["data-test"] = "t", ["style"] = "color:red", ["onclick"] = "alert(1)" };

        var field = Render<AdminTextField>(p => p.Add(x => x.AdditionalAttributes, attributes).Add(x => x.Class, "my-hook"));

        Assert.Contains("data-test=\"t\"", field.Markup);
        Assert.Contains("aria-describedby=\"x\"", field.Markup);
        Assert.DoesNotContain("color:red", field.Markup);
        Assert.DoesNotContain("alert(1)", field.Markup);
        Assert.Contains("adminkit-text-field my-hook", field.Markup);
    }

    [Fact]
    public void A_validation_message_of_the_form_shows_under_the_field()
    {
        var model = new Person { Name = string.Empty };
        var form = Render<EditForm>(p => p
            .Add(x => x.Model, model)
            .Add(x => x.ChildContent, (EditContext _) => (RenderFragment)(b =>
            {
                b.OpenComponent<DataAnnotationsValidator>(0);
                b.CloseComponent();
                b.OpenComponent<AdminTextField>(1);
                b.AddComponentParameter(2, nameof(AdminTextField.Value), model.Name);
                b.AddComponentParameter(3, nameof(AdminTextField.ValueChanged), EventCallback.Factory.Create<string?>(this, v => model.Name = v!));
                b.AddComponentParameter(4, nameof(AdminTextField.ValueExpression), (System.Linq.Expressions.Expression<Func<string?>>)(() => model.Name));
                b.CloseComponent();
            })));

        form.Find("form").Submit();

        Assert.Contains("The name is required.", form.Markup);
    }

    private sealed class Person
    {
        [Required(ErrorMessage = "The name is required.")]
        public string? Name { get; set; }
    }
}
