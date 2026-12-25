using Exceptionless.Core.Extensions;
using Exceptionless.Core.Repositories.Configuration;
using Exceptionless.Core.Validation;
using Foundatio.Repositories;
using Foundatio.Repositories.Models;
using Foundatio.Repositories.Options;
using User = Exceptionless.Core.Models.User;

namespace Exceptionless.Core.Repositories;

public class UserRepository : RepositoryBase<User>, IUserRepository
{
    private const int MaximumProductTourEntries = 100;

    public UserRepository(ExceptionlessElasticConfiguration configuration, MiniValidationValidator validator, AppOptions options)
        : base(configuration.Users, validator, options)
    {
        DefaultConsistency = Consistency.Immediate;
        AddRequiredField(u => u.EmailAddress, u => u.OrganizationIds);
    }

    public async Task<User?> RecordProductTourAsync(User user, string stateKey, DateTime recordedUtc)
    {
        const string script = """
            Instant recordedAt(def value) {
                if (value instanceof String) {
                    try {
                        return Instant.parse(value);
                    } catch (DateTimeParseException e) {}
                }
                return Instant.MIN;
            }

            if (ctx._source.product_tours == null) {
                ctx._source.product_tours = [:];
            }
            if (ctx._source.product_tours[params.key] instanceof String) {
                ctx.op = 'none';
            } else {
                ctx._source.product_tours[params.key] = params.recorded_utc;
                while (ctx._source.product_tours.size() > params.maximum_entries) {
                    def oldestKey = null;
                    def oldestDate = Instant.MAX;
                    for (def entry : ctx._source.product_tours.entrySet()) {
                        if (entry.getKey() == params.key) {
                            continue;
                        }
                        def date = recordedAt(entry.getValue());
                        if (oldestKey == null || date.isBefore(oldestDate) ||
                            (date.equals(oldestDate) && entry.getKey().compareTo(oldestKey) < 0)) {
                            oldestKey = entry.getKey();
                            oldestDate = date;
                        }
                    }
                    ctx._source.product_tours.remove(oldestKey);
                }
            }
            """;

        await PatchAsync(user.Id, new ScriptPatch(script)
        {
            Params = new Dictionary<string, object>
            {
                ["key"] = stateKey,
                ["maximum_entries"] = MaximumProductTourEntries,
                ["recorded_utc"] = recordedUtc.ToString("O")
            }
        });
        await Cache.RemoveAsync(EmailCacheKey(user.EmailAddress));

        var updatedUser = await GetByIdAsync(user.Id, o => o.Cache(false));
        // A concurrent writer may have advanced the document since this read; do not cache this snapshot.
        if (updatedUser is not null)
            await InvalidateCacheAsync(updatedUser);

        return updatedUser;
    }

    public async Task UpdateLinkedAccountDisplayAsync(User user, string provider, string providerUserId, string displayName, string displayEmail)
    {
        provider = provider.ToLowerInvariant();
        // Legacy users can have null extra data or the same link stored twice.
        bool isCurrent = user.OAuthAccounts
            .Where(a => String.Equals(a.Provider, provider, StringComparison.Ordinal) && String.Equals(a.ProviderUserId, providerUserId, StringComparison.Ordinal))
            .All(a => String.Equals(a.ExtraData?.GetString("display_name"), displayName, StringComparison.Ordinal)
                && String.Equals(a.ExtraData?.GetString("display_email"), displayEmail, StringComparison.Ordinal));
        if (isCurrent)
            return;

        const string script = """
            ctx.op = 'none';
            if (ctx._source.o_auth_accounts == null) {
                return;
            }
            for (def account : ctx._source.o_auth_accounts) {
                if (account.provider != params.provider || account.provider_user_id != params.provider_user_id) {
                    continue;
                }
                if (account.extra_data == null) {
                    account.extra_data = [:];
                }
                if (account.extra_data.display_name != params.display_name || account.extra_data.display_email != params.display_email) {
                    account.extra_data.display_name = params.display_name;
                    account.extra_data.display_email = params.display_email;
                    ctx.op = 'index';
                }
            }
            """;

        await PatchAsync(user.Id, new ScriptPatch(script)
        {
            Params = new Dictionary<string, object>
            {
                ["provider"] = provider,
                ["provider_user_id"] = providerUserId,
                ["display_name"] = displayName,
                ["display_email"] = displayEmail
            }
        });
        // Server-side patches invalidate by ID; also clear the email lookup cache.
        await InvalidateCacheAsync(user);
    }

    public async Task<User?> UpdateProfileAsync(User user, string? fullName, bool? emailNotificationsEnabled)
    {
        var fields = new Dictionary<string, object?>();
        if (fullName is not null)
            fields[InferField(u => u.FullName)] = fullName;
        if (emailNotificationsEnabled.HasValue)
            fields[InferField(u => u.EmailNotificationsEnabled)] = emailNotificationsEnabled.Value;

        if (fields.Count == 0)
            return user;

        await PatchAsync(user.Id, new PartialPatch(fields));
        // Server-side patches invalidate by ID; also clear the email lookup cache.
        await InvalidateCacheAsync(user);
        return await GetByIdAsync(user.Id, o => o.Cache(false));
    }

    public Task<bool> SetSavedViewOrdersAsync(User user, CommandOptionsDescriptor<User>? options = null)
    {
        var savedViewOrders = user.SavedViewOrders.ToList();
        return PatchAsync(user.Id, new ActionPatch<User>(currentUser =>
        {
            currentUser.SavedViewOrders.Clear();
            foreach (var savedViewOrder in savedViewOrders)
                currentUser.SavedViewOrders.Add(savedViewOrder);
        }), options);
    }

    public async Task<User?> GetByEmailAddressAsync(string emailAddress)
    {
        if (String.IsNullOrWhiteSpace(emailAddress))
            return null;

        emailAddress = emailAddress.Trim().ToLowerInvariant();
        var hit = await FindOneAsync(q => q.FieldEquals(u => u.EmailAddress, emailAddress), o => o.Cache(EmailCacheKey(emailAddress)));
        return hit?.Document;
    }

    public async Task<User?> GetByPasswordResetTokenAsync(string token)
    {
        if (String.IsNullOrEmpty(token))
            return null;

        var hit = await FindOneAsync(q => q.FieldEquals(u => u.PasswordResetToken, token));
        return hit?.Document;
    }

    public async Task<User?> GetUserByOAuthProviderAsync(string provider, string providerUserId)
    {
        if (String.IsNullOrEmpty(provider) || String.IsNullOrEmpty(providerUserId))
            return null;

        provider = provider.ToLowerInvariant();
        var results = (await FindAsync(q => q.FieldEquals(u => u.OAuthAccounts.First().ProviderUserId, providerUserId))).Documents;
        // OAuth accounts are indexed as objects, so match the provider and ID on the same account here.
        return results.FirstOrDefault(u => u.OAuthAccounts.Any(o => String.Equals(o.Provider, provider, StringComparison.Ordinal) && String.Equals(o.ProviderUserId, providerUserId, StringComparison.Ordinal)));
    }

    public async Task<User?> GetByVerifyEmailAddressTokenAsync(string token)
    {
        if (String.IsNullOrEmpty(token))
            return null;

        var hit = await FindOneAsync(q => q.FieldEquals(u => u.VerifyEmailAddressToken, token));
        return hit?.Document;
    }

    public Task<FindResults<User>> GetByOrganizationIdAsync(string organizationId, CommandOptionsDescriptor<User>? options = null)
    {
        if (String.IsNullOrEmpty(organizationId))
            return Task.FromResult(new FindResults<User>());

        var commandOptions = options.Configure();
        if (commandOptions.ShouldUseCache())
            throw new Exception("Caching of paged queries is not allowed");

        return FindAsync(q => q.FieldEquals(u => u.OrganizationIds, organizationId).SortAscending(u => u.EmailAddress), o => commandOptions);
    }

    protected override async Task AddDocumentsToCacheAsync(ICollection<FindHit<User>> findHits, ICommandOptions options, bool isDirtyRead)
    {
        await base.AddDocumentsToCacheAsync(findHits, options, isDirtyRead);

        var cacheEntries = new Dictionary<string, FindHit<User>>();
        foreach (var hit in findHits.Where(d => !String.IsNullOrEmpty(d.Document?.EmailAddress)))
            cacheEntries.Add(EmailCacheKey(hit.Document!.EmailAddress), hit);

        if (cacheEntries.Count > 0)
            await AddDocumentsToCacheWithKeyAsync(cacheEntries, options.GetExpiresIn());
    }

    protected override Task InvalidateCacheAsync(IReadOnlyCollection<ModifiedDocument<User>> documents, ChangeType? changeType = null)
    {
        var keysToRemove = documents.UnionOriginalAndModified().Select(u => EmailCacheKey(u.EmailAddress)).Distinct();
        return Task.WhenAll(Cache.RemoveAllAsync(keysToRemove), base.InvalidateCacheAsync(documents, changeType));
    }

    private static string EmailCacheKey(string emailAddress) => String.Concat("Email:", emailAddress.Trim().ToLowerInvariant());
}
