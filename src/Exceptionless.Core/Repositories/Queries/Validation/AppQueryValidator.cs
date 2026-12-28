using Foundatio.Parsers.ElasticQueries.Visitors;
using Foundatio.Parsers.LuceneQueries;
using Foundatio.Parsers.LuceneQueries.Extensions;
using Foundatio.Parsers.LuceneQueries.Nodes;
using Foundatio.Parsers.LuceneQueries.Visitors;
using Microsoft.Extensions.Logging;

namespace Exceptionless.Core.Queries.Validation;

public interface IAppQueryValidator
{
    Task<AppQueryValidator.QueryProcessResult> ValidateQueryAsync(string? query);

    Task<AppQueryValidator.QueryProcessResult> ValidateQueryAsync(IQueryNode query);

    Task<AppQueryValidator.QueryProcessResult> ValidateAggregationsAsync(string? aggs);

    Task<AppQueryValidator.QueryProcessResult> ValidateAggregationsAsync(IQueryNode query);
}

public class AppQueryValidator : IAppQueryValidator
{
    private readonly IQueryParser _parser;
    private readonly ILogger _logger;

    public AppQueryValidator(IQueryParser parser, ILoggerFactory loggerFactory)
    {
        _parser = parser;
        _logger = loggerFactory.CreateLogger(GetType());
    }

    public async Task<QueryProcessResult> ValidateQueryAsync(string? query)
    {
        if (String.IsNullOrWhiteSpace(query))
            return new QueryProcessResult { IsValid = true };

        IQueryNode? parsedResult;
        try
        {
            var context = new ElasticQueryVisitorContext { QueryType = QueryTypes.Query };
            parsedResult = await _parser.ParseAsync(query, context);
            var validationResult = context.GetValidationResult();
            if (!validationResult.IsValid)
                return new QueryProcessResult { Message = validationResult.Message };
        }
        catch (Exception ex)
        {
            _logger.LogTrace(ex, "Error parsing query: {Query}", query);
            return new QueryProcessResult { Message = ex.Message };
        }

        if (parsedResult is null)
            return new QueryProcessResult { Message = "Failed to parse query." };

        return await ValidateQueryAsync(parsedResult);
    }

    public const string LeadingWildcardMessage = "Leading wildcards such as *timeout* are not supported. Search for a whole word or a word prefix instead, such as timeout or time*.";

    public async Task<QueryProcessResult> ValidateQueryAsync(IQueryNode query)
    {
        // Elasticsearch rejects leading wildcards, which would otherwise fail the whole search.
        if (HasLeadingWildcard(query))
            return new QueryProcessResult { Message = LeadingWildcardMessage };

        var info = await ValidationVisitor.RunAsync(query);
        return ApplyQueryRules(info);
    }

    private static bool HasLeadingWildcard(IQueryNode node)
    {
        if (node is TermNode { IsQuotedTerm: false, IsRegexTerm: false, Term: { Length: > 1 } term } && (term[0] == '*' || term[0] == '?'))
            return true;

        return node.Children?.Any(HasLeadingWildcard) ?? false;
    }

    protected virtual QueryProcessResult ApplyQueryRules(QueryValidationResult result)
    {
        return new QueryProcessResult { IsValid = result.IsValid };
    }

    public async Task<QueryProcessResult> ValidateAggregationsAsync(string? aggs)
    {
        if (String.IsNullOrWhiteSpace(aggs))
            return new QueryProcessResult { IsValid = true };

        IQueryNode? parsedResult;
        try
        {
            var context = new ElasticQueryVisitorContext { QueryType = QueryTypes.Aggregation };
            parsedResult = await _parser.ParseAsync(aggs, context);
            var validationResult = context.GetValidationResult();
            if (!validationResult.IsValid)
                return new QueryProcessResult { Message = validationResult.Message };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parsing aggregation: {Aggregation}", aggs);
            return new QueryProcessResult { Message = ex.Message };
        }

        if (parsedResult is null)
            return new QueryProcessResult { Message = "Failed to parse aggregation." };

        return await ValidateAggregationsAsync(parsedResult);
    }

    public async Task<QueryProcessResult> ValidateAggregationsAsync(IQueryNode query)
    {
        var info = await ValidationVisitor.RunAsync(query, new QueryVisitorContext());
        return ApplyAggregationRules(info);
    }

    protected virtual QueryProcessResult ApplyAggregationRules(QueryValidationResult result)
    {
        return new QueryProcessResult { IsValid = result.IsValid };
    }

    public record QueryProcessResult
    {
        public bool IsValid { get; init; }
        public string? Message { get; set; }
        public bool UsesPremiumFeatures { get; set; }
    }
}
