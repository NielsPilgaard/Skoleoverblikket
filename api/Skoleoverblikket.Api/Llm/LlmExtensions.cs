using System.ClientModel;
using System.ClientModel.Primitives;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using OpenAI;

namespace Skoleoverblikket.Api.Llm;

public static class LlmExtensions
{
	public static IServiceCollection AddLlm(this IServiceCollection services)
	{
		services.AddOptions<LlmOptions>()
			.BindConfiguration(LlmOptions.SectionName)
			.ValidateDataAnnotations()
			.Validate(o => o.EveryModelHasPrice(), "Every model in Llm:Model and Llm:Models needs an InputPerM and OutputPerM of 0 or more in Llm:Prices, or the monthly budgets can't be enforced.")
			.ValidateOnStart();

		services.AddSingleton<IChatClient>(sp =>
		{
			var options = sp.GetRequiredService<IOptions<LlmOptions>>().Value;
			// The credential can't be empty. LlmClient never calls the model without a real key.
			var key = new ApiKeyCredential(options.ApiKey.Length > 0 ? options.ApiKey : "not-configured");
			return new OpenAIClient(key, new OpenAIClientOptions
			{
				Endpoint = new Uri(options.BaseUrl),
				// Per try. LlmClient has the deadline for the whole question. A normal answer takes about 4 seconds.
				NetworkTimeout = TimeSpan.FromSeconds(25),
				RetryPolicy = new ClientRetryPolicy(maxRetries: 1),
			}).GetChatClient(options.Model).AsIChatClient();
		});

		services.AddScoped<LlmClient>();
		return services;
	}
}
