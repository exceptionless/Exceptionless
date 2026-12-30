---
name: backend-repositories
description: Apply Exceptionless repository conventions when querying, caching, patching, or indexing Elasticsearch data. Read together with the foundatio-repositories skill.
---

# Backend Repositories

Read [foundatio-repositories](../foundatio-repositories/SKILL.md) first for the library: queries, aggregations, patches, pagination, and index lifecycle. It is installed from FoundatioFx, so do not edit it. This skill has only what is specific to Exceptionless, and it wins when the two differ.

## Where we differ from the library skill

- **Version:** The library skill describes the library's `main` branch, which can be ahead of any release. We pin a different build in `Exceptionless.Core.csproj`, so check that an API exists before you use it. For example, `ReindexBatchSize` and `ReindexRequestsPerSecond` are not in our version.
- **`ImmediateConsistency()`:** The library skill allows it only in tests. We also use it in production for low-volume writes that the next search must see, such as OAuth tokens, billing changes, and saved views. Keep those calls. Do not add it to event ingestion or another high-volume path. On a search, it refreshes every index the query targets first. For writes by ID, `ImmediateConsistency(shouldWait: true)` waits for the next refresh instead of forcing one. Searches, `PatchAllAsync`, and `RemoveAllAsync` can still force a refresh.
- **Raw `ElasticsearchClient`:** Use it only for what a repository method cannot do, such as migrations, index maintenance, and composite aggregations. Otherwise use `FindAsync` or `CountAsync`, `GetByIdsAsync`, `PatchAllAsync`, and `RemoveAllAsync`.
- **Backfill after a new mapping:** `references/patterns.md` suggests a script with `ctx.op = 'none'`, but its `SKILL.md` says that this skips the write. Do not use it to index existing documents again. For events, put the mapping on the existing daily indexes in a migration, such as `Migrations/010_AddEventEnvironment.cs`.

## Repositories and indexes

- Interfaces are in `src/Exceptionless.Core/Repositories/Interfaces/`. Use `IRepositoryOwnedByOrganization<T>`, `IRepositoryOwnedByProject<T>`, or `IRepositoryOwnedByOrganizationAndProject<T>` for data that an organization or project owns.
- `EventIndex` is our only `DailyIndex`. Every other index in `Configuration/Indexes/` is a `VersionedIndex`, where `.Index(start, end)` does nothing.
- Only `EventIndex` and `StackIndex` define short field names, in their `Alias` class, such as `organization` and `project`. For other indexes, use the stored name in a `FilterExpression`, such as `organization_id`. An unmapped name returns no results and no error.
- Inside a repository, use `InferField(d => d.Property)` for a field in an aggregation or a raw request, not a string.

## Query extensions

These are in `src/Exceptionless.Core/Repositories/Queries/`.

| Method | Purpose |
| --- | --- |
| `.Organization(id)` / `.Organization(ids)` | Filter by organization |
| `.Project(id)` / `.Project(ids)` | Filter by project |
| `.Stack(id)` / `.Stack(ids)` | Filter by stack |
| `.ExcludeStack(id)` / `.ExcludeStack(ids)` | Exclude stacks |
| `.AppFilter(filter)` | Limit results to the allowed organizations, projects, or stack, and to their retention period |
| `.EnforceEventStackFilter()` | Resolve stack fields in an event filter to stack IDs |
| `.SystemFilter(query)` | Add a query built earlier, usually one with an `AppFilter` (library method) |
| `.SortExpression(sort)` | Sort by an expression from the user (library method) |

**An empty list or a null filter does not limit the query.** `.Project(ids)`, `.Stack(ids)`, and `.ExcludeStack(ids)` add no filter for an empty list, and `.AppFilter(null)` adds none either. Return early when the list is empty, or the query can read, patch, or delete too much. Only `.Organization(ids)` throws.

## Pagination

Never page with `while (true) { ... break; }`. Use `do`/`while` or `while (condition)`, and check the cancellation token in the condition.

## Caching

These facts are from the source of `ElasticReadOnlyRepositoryBase` in the version we pin. Check them again after an upgrade.

- `FindOneAsync` with `o.Cache(cacheKey)` caches its result for `DefaultCacheExpiration` (5 minutes), **also when it finds nothing**. Until then no search runs, even when the document is searchable after a second. Derive a related lifetime from `DefaultCacheExpiration` instead of writing a number.
- A get by ID reads a new document at once. A search finds it only after the index refreshes.
- `GetByIdAsync` and `GetByIdsAsync` do not return a soft-deleted document, but they pass it to `AddDocumentsToCacheAsync` first. An override that caches by another key must skip deleted documents, because `FindOneAsync` returns a cached document without checking it.
- A `PartialPatch` or `ScriptPatch` clears the cache by ID only, so an `InvalidateCacheAsync` override for custom keys does not run. Clear those keys yourself.
- `Cache` already adds the entity name to each key. Use `GetCachedFindHit(options)` to read a cached result.
