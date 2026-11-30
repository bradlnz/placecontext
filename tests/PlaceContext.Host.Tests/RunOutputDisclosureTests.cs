using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.JSInterop;
using PlaceContext.Host.Components.Shared;
using PlaceContext.Host.Components.ViewModels;

namespace PlaceContext.Host.Tests;

public sealed class RunOutputDisclosureTests
{
    [Fact]
    public async Task Tool_output_is_not_built_until_open_and_is_released_on_close()
    {
        var js = new RecordingJs();
        await using var services = new ServiceCollection().AddLogging()
            .AddSingleton<IJSRuntime>(js).AddTransient<RunOutputViewModel>().BuildServiceProvider();
        await using var renderer = new InteractiveRenderer(services, services.GetRequiredService<ILoggerFactory>());
        await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var payload = new string('x', 100_000);
            var contentRenders = 0;
            var id = renderer.Add(new RunOutputDisclosure());
            await renderer.Render(id, ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(RunOutputDisclosure.Summary)] = (RenderFragment)(b => b.AddContent(0, "Action result")),
                [nameof(RunOutputDisclosure.ChildContent)] = (RenderFragment)(b =>
                {
                    contentRenders++;
                    b.OpenComponent<RunOutput>(0);
                    b.AddComponentParameter(1, nameof(RunOutput.Value), payload);
                    b.CloseComponent();
                })
            }));
            Assert.Equal(0, contentRenders);
            Assert.Empty(js.Calls);

            await renderer.ClickSummary(id);
            Assert.Equal(1, contentRenders);
            var initialized = Assert.Single(js.Calls);
            Assert.Equal("pcmonaco.init", initialized.Name);
            Assert.Equal(payload, initialized.Args[1]);

            await renderer.ClickSummary(id);
            Assert.Equal(1, contentRenders);
            Assert.Equal("pcmonaco.destroy", js.Calls[1].Name);
            Assert.Equal(initialized.Args[0], js.Calls[1].Args[0]);

            await renderer.ClickSummary(id);
            Assert.Equal(2, contentRenders);
            Assert.Equal("pcmonaco.init", js.Calls[2].Name);
            Assert.NotEqual(initialized.Args[0], js.Calls[2].Args[0]);
        });
    }

#pragma warning disable BL0006 // Invoke the real Blazor event and component lifetime.
    private sealed class InteractiveRenderer(IServiceProvider services, ILoggerFactory logger) : Renderer(services, logger)
    {
        public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();
        public int Add(IComponent component) => AssignRootComponentId(component);
        public Task Render(int id, ParameterView parameters) => RenderRootComponentAsync(id, parameters);

        public Task ClickSummary(int id)
        {
            var frames = GetCurrentRenderTreeFrames(id);
            var click = frames.Array.Take(frames.Count)
                .Single(frame => frame.FrameType == RenderTreeFrameType.Attribute && frame.AttributeName == "onclick");
            return DispatchEventAsync(click.AttributeEventHandlerId, null, new MouseEventArgs());
        }

        protected override Task UpdateDisplayAsync(in RenderBatch renderBatch) => Task.CompletedTask;
        protected override void HandleException(Exception exception) => throw exception;
    }
#pragma warning restore BL0006

    private sealed class RecordingJs : IJSRuntime
    {
        public List<(string Name, object?[] Args)> Calls { get; } = [];
        public ValueTask<T> InvokeAsync<T>(string name, object?[]? args) => InvokeAsync<T>(name, default, args);
        public ValueTask<T> InvokeAsync<T>(string name, CancellationToken ct, object?[]? args)
        {
            Calls.Add((name, args ?? []));
            return ValueTask.FromResult(default(T)!);
        }
    }
}
