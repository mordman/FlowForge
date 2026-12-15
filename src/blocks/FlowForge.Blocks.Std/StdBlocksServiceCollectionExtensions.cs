using FlowForge.Blocks;
using Microsoft.Extensions.DependencyInjection;

namespace FlowForge.Blocks.Std;

/// <summary>Стандартные блоки M1 (§4, Приложение А) + runtime-реестр BlockRegistry.</summary>
public static class StdBlocksServiceCollectionExtensions
{
    public static IServiceCollection AddStandardBlocks(this IServiceCollection services)
    {
        services.AddBlock<ReadCsvBlock>();
        services.AddBlock<WriteCsvBlock>();
        services.AddBlock<ParseJsonBlock>();
        services.AddBlock<BuildJsonBlock>();
        services.AddBlock<MapFieldsBlock>();
        services.AddBlock<FilterRowsBlock>();
        services.AddBlock<SetFieldsBlock>();
        services.AddBlock<SplitOutBlock>();
        services.AddBlock<LimitBlock>();

        services.AddBlock<StartBlock>();
        services.AddBlock<IfElseBlock>();
        services.AddBlock<SwitchBlock>();
        services.AddBlock<DelayBlock>();
        services.AddBlock<MergeBlock>();
        services.AddBlock<SplitInBatchesBlock>();
        services.AddBlock<RespondToWebhookBlock>();
        services.AddBlock<ErrorTriggerBlock>();
        services.AddBlock<NoOpBlock>();

        services.AddBlock<SetVariableBlock>();
        services.AddBlock<GetVariableBlock>();
        services.AddBlock<JavaScriptBlock>();
        services.AddBlock<ExpressionBlock>();
        services.AddBlock<LogBlock>();

        return services.AddBlockRegistry();
    }
}
