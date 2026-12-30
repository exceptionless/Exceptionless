---
title: "Stacking"
description: "How Exceptionless groups events into stacks: platform-aware error signatures, stacking versions, the project's stacking settings, and manual stacking keys."
redirectFrom:
  - from: /docs/manual-stacking/
    anchor: manual-stacking
sources:
  - src/Exceptionless.Core/Pipeline/010_AssignToStackAction.cs
  - src/Exceptionless.Core/Utility/ErrorSignature.cs
  - src/Exceptionless.Core/Plugins/EventProcessor/Default/03_ManualStackingPlugin.cs
  - src/Exceptionless.Core/Plugins/EventProcessor/Default/10_NotFoundPlugin.cs
  - src/Exceptionless.Core/Plugins/EventProcessor/Default/15_SourceMapPlugin.cs
  - src/Exceptionless.Core/Plugins/EventProcessor/Default/12_ErrorParsingPlugin.cs
  - src/Exceptionless.Core/Plugins/EventProcessor/Default/20_StackingPlugin.cs
  - src/Exceptionless.Core/Stacking/StackingEngine.cs
  - src/Exceptionless.Core/Stacking/StackingVersions.cs
  - src/Exceptionless.Core/Stacking/MessageParameterizer.cs
  - src/Exceptionless.Core/Stacking/LegacyStackSignature.cs
  - src/Exceptionless.Core/Stacking/Platforms/DotNet/DotNetPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/JavaScript/JavaScriptPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Python/PythonPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Go/GoPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Php/PhpPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Ruby/RubyPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Java/JavaPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Rust/RustPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Dart/DartPlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Apple/ApplePlatform.cs
  - src/Exceptionless.Core/Stacking/Platforms/Elixir/ElixirPlatform.cs
  - src/Exceptionless.Core/Stacking/TraceShape.cs
  - src/Exceptionless.Core/Stacking/Rules/ProjectStackingRules.cs
  - src/Exceptionless.Core/Stacking/Rules/StackingRules.cs
  - src/Exceptionless.Core/Stacking/Rules/BuiltInStackingRules.cs
  - src/Exceptionless.Core/Stacking/Rules/LegacyStackingSettings.cs
  - src/Exceptionless.Core/Stacking/Rules/BuiltIn/dotnet/base.rules
  - src/Exceptionless.Core/Stacking/Rules/BuiltIn/javascript/react.rules
  - src/Exceptionless.Web/ClientApp/src/lib/features/projects/components/project-stacking-settings.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/projects/components/stacking-built-in-rules.svelte
  - src/Exceptionless.Core/Plugins/Formatting/Default/05_ManualStackingFormattingPlugin.cs
  - src/Exceptionless.Core/Extensions/MethodExtensions.cs
  - src/Exceptionless.Core/Models/Data/ManualStackingInfo.cs
  - src/Exceptionless.Web/ClientApp/src/routes/(app)/project/[projectId]/settings/+page.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/stacks/components/stack-options-dropdown-menu.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/stacks/components/dialogs/stacking-information-dialog.svelte
  - Exceptionless.Net:src/Exceptionless/Extensions/EventBuilderExtensions.cs
  - Exceptionless.Net:src/Exceptionless/Extensions/EventExtensions.cs
  - Exceptionless.JavaScript:packages/core/src/EventBuilder.ts
---

# Stacking

Exceptionless groups events that have the same cause into a stack, so a thousand occurrences of one bug show up as one
item with a count. This page explains how events are grouped, what you can change, and how to group events yourself.

## How a stack is chosen

When an event arrives, Exceptionless builds a set of named values that describe its cause, called the signature. It
hashes those values and looks for a stack in the same project with the same hash. If there is one, the event joins it.
If not, a new stack is created, and the event is its first occurrence.

A few things follow from this:

- Stacks belong to a project. The same error in two projects makes two stacks.
- The environment, version, tags, and user are not part of the signature. The same error in staging and production lands
  in one stack; filter by [environment](/docs/environments/) to tell them apart.
- The signature is set when the event is processed. Changing a stacking setting affects new events only; existing events
  stay in the stacks they joined, and a change can start new stacks for errors you already have.
  With platform-aware stacking, a new stack takes over the status of the old one if the error happens again within 30
  days of the change. Exceptionless remembers a project's last five settings for this, so after more changes than that an
  older stack may not be found. A status that was taken over doesn't expire.
- The stack title comes from the event that created the stack.

## Signatures by event type

| Event type                    | Signature values                                                                                                                                                      |
| ----------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Error (`error`)               | Depends on the project's [stacking version](#stacking-versions). See [How errors are stacked](#how-errors-are-stacked).                                               |
| Log (`log`)                   | Platform-aware stacking: `Type`, `Source`, the level and the message with its variable parts removed. Legacy: `Type` and `Source`. See [Log messages](#log-messages). |
| Feature usage (`usage`)       | `Type` and `Source`, where the source is the feature name.                                                                                                            |
| Not found (`404`)             | `Type` and `Source`, the request path such as `GET /products/<n>`. Platform-aware stacking removes ids from the path; legacy keeps the exact path.                    |
| Any other type                | `Type` and `Source`.                                                                                                                                                  |
| Any event with a stacking key | Only the [manual stacking](#manual-stacking) values. Nothing else is used, not even the type.                                                                         |

### Log messages {#log-messages}

With platform-aware stacking, each kind of message a logger writes is its own stack: the source (such as a logger
category), the level and the message with its variable parts removed, the same way error messages are. So
`Order 1234 placed for bob@example.com` and `Order 5678 placed for amy@example.com` from one logger at one level share a
stack titled with the first message, and a new kind of warning gets its own stack, counts and new-stack notification.
Levels are compared by meaning, so `Information` and `info` are the same level. Log level settings still apply per
source.

One source can start up to 100 of these stacks. After that, new kinds of message share one stack for the source, until
the source has gone 30 days without starting another. If a source reaches the limit, add a `parameterize` rule for the
words that vary. The count starts over when you change the project's stacking rules or reset its data.

Your project's [stacking rules](#stacking-rules) apply to log messages too: `parameterize` removes more variable words,
and `group` or `split` rules with a `message:` matcher combine or divide log stacks.

### 404 paths {#not-found-paths}

With platform-aware stacking, the parts of a 404 path that change from request to request become placeholders: numbers,
GUIDs, emails, hashes, random tokens and content hashes in file names. `GET /products/1234` and `GET /products/5678`
share the stack `GET /products/<n>`, and requests for an old bundle such as `/assets/index-BdSh3kQ9.js` share
`/assets/index-<hash>.js`. Paths that differ by name, such as `/wp-login.php` and `/.env`, stay separate stacks.

## How errors are stacked {#how-errors-are-stacked}

Clients send each error's stack trace as text, exactly as the runtime printed it, in `raw_stack_trace`. The server works
out the platform from the trace (or from the client's `platform` value or user agent), parses it into frames, and builds
the signature. Because all of this happens on the server, improvements don't need a client update. Changes to how traces
are parsed and signatures are built ship as a new [stacking version](#stacking-versions) that each project upgrades to
when it's ready; improvements to the [built-in rules](#built-in-rules) reach every project as they ship.

The server parses .NET (including Unity, Xamarin and MAUI), JavaScript, Java (and Kotlin, Scala, Clojure, Groovy and
Android), Python, Go, PHP, Ruby, Rust, Dart and Flutter, Swift and Objective-C crash reports, and Elixir and Erlang
stack traces. Traces from other languages stack by the error type, the message and the trace's shape, with line numbers,
addresses and IDs removed.

The signature is the error type plus the place in your code where the error happened:

1. **Find your code.** Exceptionless walks from the innermost error out and takes the first frame in your app's own
   code. Frames from the runtime, frameworks, libraries and third-party scripts don't count. Each platform knows its
   own: `System.*` and `Microsoft.*`, Entity Framework, Hangfire, Polly and other common .NET libraries; `node_modules`,
   Node.js internals, React, Angular, Vue, Svelte, Next.js, bundler runtimes, vendor bundles, browser extensions and
   analytics scripts in JavaScript; the JDK, Kotlin and Android runtimes, Spring, Hibernate, servlet containers, Netty,
   Reactor, Jackson and JDBC drivers on the JVM; the standard library, `site-packages`, Django, Flask, FastAPI, Celery
   and SQLAlchemy in Python; `vendor`, Laravel, Symfony, Doctrine, WordPress, Drupal and Magento core in PHP; gems and
   Rails in Ruby; the standard library and module cache in Go. These lists are [built-in rules](#built-in-rules) you can
   see, add to and turn off. When no frame is your code, the innermost library frame is used, in preference to the
   runtime's own.
2. **Name the location in a way that survives a new build.** Line and column numbers are never used.
   - .NET: the namespace, type and method, with compiler-generated names folded back into the method you wrote, so
     `OrderService.<PlaceOrderAsync>d__5.MoveNext` and the same method after a rebuild are both
     `OrderService.PlaceOrderAsync`. Lambdas and local functions stack under the method that declares them. Minimal API
     endpoints written as lambdas in `Program.cs` are told apart by their parameters, or by their message when they're
     async or take none.
   - JavaScript: the function name and the script path, without the origin, query string, content hash
     (`index-BdSh3kQ9.js` becomes `index.js`) or deployment directory. The receiver Chrome prints
     (`CheckoutForm.submitOrder`) is left out, because Firefox and Safari don't print it. A frame from a source-mapped
     script uses the original file and function. Server paths drop the deployment folder (`/app`, `/var/task`, a release
     directory), and scripts inline in a page are named `(page)`, so the page's URL doesn't split the stack. Minified
     names change with every build and are left out. Messages that browsers word differently
     (`undefined is not an object` in Safari, `x is undefined` in Firefox) are matched to one wording.
   - Java, Kotlin and Scala: the package, class and method, with lambdas, anonymous classes, Kotlin coroutines and Scala
     closures folded into the method that declares them, and Spring and Hibernate proxy classes
     (`UserService$$SpringCGLIB$$0`) folded into the class you wrote. Obfuscated Android release builds use the message
     instead, because R8 renames classes in every build.
   - Python and Ruby: the function or method and the last two parts of its file path. PHP: the class and method, or the
     function's name, with closures and anonymous classes named by the class or file that declares them. Go: the package
     and function, with pointer receivers and closure numbers removed.
   - Rust: the module path and function, without symbol hashes. Dart: the file and method. Swift and Objective-C: the
     type and method from the crashed thread. Elixir and Erlang: the module and function.
   - A Python exception raised while handling another one is its own problem: only an explicit cause (`raise ... from`)
     is treated as the error it came from.
3. **Use the error type the developer cares about.** Wrapper exceptions such as `TargetInvocationException`,
   `AggregateException` with one child, Entity Framework's `DbUpdateException`, Java's `InvocationTargetException` and
   `ExecutionException`, and Spring's and Hibernate's data access exceptions take their type from the error they wrap,
   so a duplicate key and a deadlock behind the same save are separate stacks.
4. **Add codes that tell errors of one type apart:** a SQL error number or SQL state, an Oracle `ORA-` code, an HTTP
   status code, a gRPC status, an `errno`, a socket error, a cloud SDK error code, a Node.js error code like `ENOENT`,
   an Axios error code, or a React or Angular error code. An error's own `code` value is used when no rule reads one.
5. **Add the component** when a React error has no frame in your code: the first component in its component stack.
6. **Add the message when the location can't tell problems apart:** when the error has no stack trace, no frame in your
   code, only minified frames without a source map, or a type that carries nothing but its message, such as Go's
   `errors.New`. Ids, numbers, GUIDs, URLs, emails, IP addresses and dates are replaced with placeholders first, so
   `Order 1234 not found` and `Order 5678 not found` stack together. The port after an IP address or `localhost` is kept
   when it's below 32768, so a database and a cache that refuse connections on the same address are separate stacks.

An aggregate error with several children stacks with the child whose signature sorts first, so the order of the children
doesn't matter.

To see the values that grouped a stack, use [View Stacking Information](#see-why-events-were-grouped).

## Stacking rules {#stacking-rules}

Stacking rules decide which frames are your code, which error types and codes matter, and which errors share a stack.
Find them on the project's **Settings** page under **Error Stacking**. Rules apply to
[platform-aware stacking](#stacking-versions) and affect new events only.

Write one rule per line: matchers, `->`, then an action.

```text
# Frames: mark code as yours or as library code.
path:**/legacy-vendor/** -> library
namespace:Acme.Plugins -> app

# Grouping: put matching errors in one stack, or give them stacks of their own.
type:System.TimeoutException message:"*upstream*" -> group upstream-timeout
type:*HttpRequestException -> split http

# Codes and messages.
type:Acme.ApiException property:ErrorCode -> code ApiError
message:"Quota exceeded for tenant *" -> message "Quota exceeded for tenant"
-> parameterize "order-*-failed"
```

- Lines starting with `#` are comments. Comment lines right above a rule describe it.
- Every matcher on a line must match. Commas separate alternatives: `type:TimeoutException,TaskCanceledException`.
- Quote values with spaces or commas: `message:"Request failed*"`.
- `*` matches anything, `?` one character. An empty value, `path:""`, matches a frame or error that has none.
- Matching is case-sensitive, except `message:` and `property:`.

### Matchers {#rule-matchers}

| Matcher       | Matches                                                                                                                                |
| ------------- | -------------------------------------------------------------------------------------------------------------------------------------- |
| `function:`   | The frame's full name, such as `Acme.Orders.OrderService.Save` or `submitOrder`.                                                       |
| `namespace:`  | The frame's namespace, package or module, or any parent of it: `namespace:Acme.Plugins` matches `Acme.Plugins.Loader`.                 |
| `path:`       | The frame's file or script URL. `*` stays within one folder and `**` crosses folders: `path:**/vendor/**`.                             |
| `file:`       | The file name alone, such as `file:polyfills.js`.                                                                                      |
| `type:`       | The error type, by full or short name: `type:SqlException` matches `Microsoft.Data.SqlClient.SqlException`.                            |
| `message:`    | The whole error message, ignoring case. Use `*` around the part you care about. `{code}` captures a code: `message:"*error #{code}*"`. |
| `property:`   | An error property holding a code, such as `property:ErrorCode`.                                                                        |
| `value:`      | Which codes count, for `code` and `message` rules: `property:code value:E* -> code Code`.                                              |
| `submission:` | How the client submitted the error, such as `submission:$exceptionHandler`.                                                            |
| `data:`       | The event data key that holds a component stack, for `component` rules.                                                                |

### Actions {#rule-actions}

| Action                     | Uses                             | What it does                                                                                                    |
| -------------------------- | -------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| `app`                      | frame matchers                   | Matching frames are your code and can be the stacking target.                                                   |
| `library`                  | frame matchers                   | Matching frames are skipped when looking for your code.                                                         |
| `unwrap`                   | `type:`                          | The error takes its type from the error it wraps.                                                               |
| `use-wrapper`              | `type:`                          | A refused connection or similar takes its type (and location, if no frame is yours) from the error wrapping it. |
| `include-message`          | `type:`                          | The message is part of the signature, for types that carry nothing but their message.                           |
| `code <Key>`               | `type:`, `message:`, `property:` | Adds a code, from a property or a `{code}` in the message, to the signature as `<Key>`.                         |
| `message "<text>"`         | `message:` and more              | Uses this text as the message in the signature. `{code}` puts back the captured code.                           |
| `group <key>`              | `type:`, `message:`              | Every matching error goes into one stack for the key.                                                           |
| `split <key>`              | `type:`, `message:`              | Keeps the usual signature and adds the key, so matching errors get stacks of their own.                         |
| `parameterize "<pattern>"` | optional `type:`                 | Removes a variable part from messages: `*` marks it, so `"tenant *"` turns `tenant acme` into `tenant <param>`. |
| `component`                | one `data:` key                  | When no frame is your code, stacks by the first component in that component stack.                              |

`group` and `split` rules also look at the errors inside an aggregate error. When it has several, a `group` rule applies
only when every one of them matches, so an unrelated error isn't hidden in the group, and a `split` rule applies when any
of them matches. A rule that matches the aggregate itself always applies.

A `*` in a `parameterize` pattern stops at a space or at the character after it in the pattern, so `order-*-failed`
matches `order-1234-failed`.

### Built-in rules {#built-in-rules}

Exceptionless ships rules for each platform and the frameworks on it: .NET, ASP.NET Core, Entity Framework, Hangfire,
Polly, Unity; Spring, Hibernate, servlet containers, gRPC and Android; React, Angular, Vue, Next.js and bundlers;
Django, SQLAlchemy and AWS in Python; Rails; Laravel, Symfony, WordPress, Drupal and Magento; and more. They're listed
under **Built-in Rules**: the page sums up the rules for the platforms your project sends, and **Show built-in rules**
lists them, grouped by platform and framework. Most projects never need to change them.

- Built-in rules improve over time. Your project gets every change automatically, except to rules you turn off or
  replace, and a change can regroup the errors that rule is about.
- Turn off a whole rule set, such as **Entity Framework Core**, or a single rule.
- Choose **Add a rule like this** on a rule to start one of your own from it. The built-in rule keeps applying (and
  keeps getting improvements), and yours comes first, so it only needs to cover what you want handled differently.
- Choose **Replace** to take a rule over completely. An `# overrides <id>@<revision>` line above your rule links it to
  the built-in rule, which stops applying. A rule's id, such as `dotnet/efcore:library-save-changes`, never changes;
  its revision changes whenever the rule does.
- Only your changes are saved. When a rule you turned off or replaced changes, the page says so: keep your choice, or
  turn the rule back on to get the new version.

### Which rule wins {#rule-precedence}

Your rules come first, in order, then the built-in rules, then the project's [User Namespaces](#stacking-settings). The
first rule that matches a frame or an error decides, except `code` rules, which each add their own code. Frames a
platform always skips, such as compiler-generated methods, are checked after your rules and before the built-in ones. A
frame no rule matches is your code.

A project can have up to 200 rules and 10,000 characters. If your rules take too much work on one very large event, such
as many wildcards against thousands of long frames, that event is stacked without them.

### Test rules before you save {#test-rules}

Choose **Test rules** to restack your project's 1,000 most recent errors with the draft rules and built-in changes,
without saving them. The results list the stacks that would be combined or divided and how many errors each rule
matched. Rules that match nothing say **No matches**. Saving runs the same test first, and asks before saving changes
that would combine or divide stacks.

## Stacking versions {#stacking-versions}

How errors are stacked is versioned, so an improvement never regroups a project's errors without warning. A project
stays on its version until someone upgrades it, and a version can't be downgraded.

| Version | Name           | What it does                                                                                                                                   |
| ------- | -------------- | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| 2       | Platform-aware | [How errors are stacked](#how-errors-are-stacked). New projects use this version.                                                              |
| 1       | Legacy         | The type and the first frame in a user namespace (including parameter names), or a hash of the whole stack trace text for errors sent as text. |

To upgrade, open the project's **Settings** page, find **Error Stacking** and choose **Upgrade stacking**. The app shows
a preview first: it restacks your 1,000 most recent errors with the new version and lists the stacks that would be
combined or divided.

After an upgrade, new errors go into stacks built with the new version, so errors you already had start new stacks. A
new stack that continues an old one takes over its status (fixed, snoozed, ignored or discarded), whether it's critical,
its references and its description, and isn't reported as a new error. Old stacks keep their events and history and stop
getting new events. When the new version combines old stacks with different statuses, the new stack opens as soon as errors from
both have arrived, so ignoring one problem never hides another. For a day after the upgrade, new stacks don't send new
error notifications. You can't go back to an earlier version.

Log messages and 404s start new stacks after an upgrade too, since they stack by [message](#log-messages) and by
[path without ids](#not-found-paths). A new log or 404 stack stays ignored, snoozed or discarded when its old source or
path stack was; otherwise it starts open, and like new error stacks it isn't reported as new for the first day.

If you're also moving your clients to sending raw stack traces, upgrade stacking first. Platform-aware stacking groups
an error the same way whether a client sends parsed frames or the raw trace, and legacy stacking doesn't.

### Legacy stacking {#legacy-stacking}

On the legacy version, Exceptionless starts at the innermost exception and walks out through the inner exceptions,
reading each stack trace from the top. The first frame that counts as your code is the stacking target:

- A frame with no namespace, as in most JavaScript stack traces, always counts as your code, even when the project has
  **User Namespaces** set.
- For frames with a namespace: if the project has **User Namespaces** set, a frame is your code when its namespace
  starts with one of them. Otherwise, any namespace that doesn't start with `System` or `Microsoft` is your code.
- Frames whose method signature contains one of the project's **Common Methods** are skipped, in either case.

Stacking rules don't apply to legacy stacking.

When no frame qualifies, Exceptionless uses the innermost exception's target method, then its top stack frame, and
finally the exception type alone. The method value is the full method signature, including generic arguments and
parameters, so compiler-generated names (async methods, lambdas) can change between builds and start new stacks.

## Stacking settings

The **Settings** page has more stacking settings under **Error Stacking**:

- **User Namespaces**: a comma-delimited list of the namespaces your code belongs to, such as `Contoso`. When set,
  frames whose namespace starts with one of these (`Contoso.Web` and `ContosoShared`, or only `Contoso.Web` when you
  write `Contoso.`) and frames with no namespace are your code, and frames in any other namespace are library code. Only
  the first 10,000 characters are used. With platform-aware stacking it applies after your rules and the built-in rules, so built-in rules
  (such as skipping Entity Framework's `SaveChanges` in your `DbContext`) still apply inside your namespaces.
- **Common Methods** ([legacy stacking](#legacy-stacking) only): a comma-delimited list of method names that should
  never be stacking targets, such as `Assert` or `ThrowIfInvalid`. When the setting is empty,
  `DataContext.SubmitChanges` and `Entities.SaveChanges` are skipped; setting a value replaces those defaults.

Upgrading to platform-aware stacking turns Common Methods into a [stacking rule](#stacking-rules), shown in the upgrade
preview; the built-in rules cover the defaults:

```text
# From the Common Methods setting: frames whose name contains one of these are library code.
function:*Assert*,*ThrowIfInvalid* -> library
```

See [Projects](/docs/project-settings/) for the rest of the project settings.

## See why events were grouped

To see the values that grouped a stack, open the stack, click the **Stack options** gear button next to the status
button, and choose **View Stacking Information**.

![The Stack Options menu with View Stacking Information](/assets/img/docs/managing-stacks-options-menu-light.webp)

The **Stacking Information** dialog lists each signature value, such as `ExceptionType` and `Method` for an error,
`Type` and `Source` for a log, or your own key for a manually stacked event.

## Manual stacking {#manual-stacking}

Set a manual stacking key when you want to choose the grouping yourself. Every event in a project with the same key goes
to the same stack, regardless of its type, message, or stack trace. Some uses:

- Keep all errors from a new or critical feature in one stack, so you can watch them and set
  [notifications](/docs/notifications/) on it.
- Split log messages that share a source into separate stacks.
- Group events that Exceptionless would put in different stacks, such as the same failure thrown from several places.

You can also give the stack a title. The title is used when the stack is created; otherwise the stack gets its usual
title.

```csharp tab=".NET"
using Exceptionless;

try {
    throw new ApplicationException("Unable to create order from quote.");
} catch (Exception ex) {
    ex.ToExceptionless()
        .SetManualStackingKey("Order creation", "order-creation")
        .Submit();
}
```

```ts tab="JavaScript"
import { Exceptionless } from "@exceptionless/browser" // or "@exceptionless/node"

try {
  throw new Error("Unable to create order from quote.")
} catch (error) {
  await Exceptionless.createException(error)
    .setManualStackingKey("order-creation", "Order creation")
    .submit()
}
```

```bash tab="curl"
curl -X POST https://api.exceptionless.io/api/v2/events \
  -H "Authorization: Bearer YOUR_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
    "type": "error",
    "message": "Unable to create order from quote.",
    "@error": {
      "message": "Unable to create order from quote.",
      "type": "System.ApplicationException",
      "raw_stack_trace": "   at Orders.QuoteService.CreateOrder()"
    },
    "@stack": {
      "title": "Order creation",
      "signature_data": { "ManualStackingKey": "order-creation" }
    }
  }'
```

The title is optional. Note the argument order: in .NET it's `SetManualStackingKey(title, key)` or
`SetManualStackingKey(key)`, and in JavaScript it's `setManualStackingKey(key, title?)`.

To group by more than one value, pass a dictionary of values instead: `SetManualStackingInfo` in .NET and
`setManualStackingInfo` in JavaScript. Over HTTP, put any keys you like in `signature_data` under the `@stack` data key.
You can also set the key from a client plugin for every event that matches a condition; see
[.NET plugins](/docs/clients/dotnet/plugins/).

Manual stacking replaces the automatic signature, so the stacking settings above don't apply to these events.

## Related pages

- [Stacks](/docs/managing-stacks/): fix, snooze, ignore, discard, and delete stacks.
- [Releases and regressions](/docs/versioning/): what happens when a fixed stack gets a new event.
- [Event format](/docs/reference/event-format/): the `@error` and `@stack` data keys.
