using PlaceContext.Sdk;

await new PlaceContextApp("orders-dotnet").Register<Orders>().Register<CancellationExample>().RunAsync(args);
