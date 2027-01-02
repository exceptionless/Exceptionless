---
title: "Stacking"
description: "How Exceptionless groups events into stacks: automatic signatures for errors, logs and 404s, stacking rules, and manual stacking keys."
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
  - src/Exceptionless.Core/Services/StackMergeService.cs
  - src/Exceptionless.Core/Services/StackDuplicateService.cs
  - src/Exceptionless.Core/Stacking/StackSimilarity.cs
  - src/Exceptionless.Core/Stacking/LogMessageTemplate.cs
  - src/Exceptionless.Core/Stacking/StackSignatureCalculator.cs
  - src/Exceptionless.Core/Jobs/WorkItemHandlers/LearnLogMessagesWorkItemHandler.cs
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
  - src/Exceptionless.Web/ClientApp/src/lib/features/stacks/components/dialogs/stack-grouping-dialog.svelte
  - src/Exceptionless.Web/ClientApp/src/lib/features/stacks/components/dialogs/duplicate-stacks-dialog.svelte
  - Exceptionless.Net:src/Exceptionless/Extensions/EventBuilderExtensions.cs
  - Exceptionless.Net:src/Exceptionless/Extensions/EventExtensions.cs
  - Exceptionless.JavaScript:packages/core/src/EventBuilder.ts
---

# Stacking

Exceptionless groups events that have the same cause into a stack, so a thousand occurrences of one bug show up as one
item with a count. This happens on its own, and there's nothing to set up. This page explains how events are grouped,
and what to do when you'd group them differently:

| You want to                                        | Do this                                                               |
| -------------------------------------------------- | --------------------------------------------------------------------- |
| Know why events share a stack                      | Open **Stack options** > [**Grouping**](#see-why-events-were-grouped) |
| Put stacks that are the same problem together      | [Merge them](/docs/managing-stacks/#merge-stacks). New events follow  |
| Undo a merge                                       | [Separate the stack](/docs/managing-stacks/#separate-stacks)          |
| Change how a whole kind of error or log is grouped | Add a [stacking rule](#stacking-rules)                                |
| Choose the stack in your code                      | Set a [manual stacking key](#manual-stacking)                         |

## How a stack is chosen

When an event arrives, Exceptionless builds a set of named values that describe its cause, called the signature. It
hashes those values and looks for a stack in the same project with the same hash. If there is one, the event joins it.
If not, a new stack is created, and the event is its first occurrence.

A few things follow from this:

- Stacks belong to a project. The same error in two projects makes two stacks.
- The environment, version, tags, and user are not part of the signature. The same error in staging and production lands
  in one stack; filter by [environment](/docs/environments/) to tell them apart.
- The signature is set when the event is processed. Changing a stacking setting affects new events; the events you
  already have only move when their stack is merged into another one. See
  [When grouping changes](#when-grouping-changes).
- The stack title comes from the event that created the stack.

## Signatures by event type

| Event type                    | Signature values                                                                                                                     |
| ----------------------------- | ------------------------------------------------------------------------------------------------------------------------------------ |
| Error (`error`)               | The error type and where in your code it happened. See [How errors are stacked](#how-errors-are-stacked).                            |
| Log (`log`)                   | `Type`, `Source`, the level, and the message with its variable parts removed. See [Log messages](#log-messages).                     |
| Feature usage (`usage`)       | `Type` and `Source`, where the source is the feature name.                                                                           |
| Not found (`404`)             | `Type` and `Source`, the request path such as `GET /products/<n>`. Ids are removed from the path. See [404 paths](#not-found-paths). |
| Any other type                | `Type` and `Source`.                                                                                                                 |
| Any event with a stacking key | Only the [manual stacking](#manual-stacking) values. Nothing else is used, not even the type.                                        |

### Log messages {#log-messages}

Each kind of message a logger writes is its own stack: the source (such as a logger category), the level and the message
with its variable parts removed, the same way error messages are. So `Order 1234 placed for bob@example.com` and
`Order 5678 placed for amy@example.com` from one logger at one level share a stack titled with the first message, and a
new kind of warning gets its own stack, counts and new-stack notification. Levels are compared by meaning, so
`Information` and `info` are the same level. Log level settings still apply per source.

Numbers, GUIDs, emails, and URLs are easy to recognize as variable. Names aren't, so Exceptionless learns them from your
messages. When a source has logged at least 8 messages that differ in one word, such as `Customer Alice signed in` and
`Customer Bob signed in`, their stacks become one stack named `Customer * signed in`, and a rule for the pattern is
added to your [stacking rules](#stacking-rules) so new messages join it. An error with the same words as these info
messages still gets a stack of its own. Messages where you already changed something, such as ignoring one of the
stacks, are left alone. If one of the messages matters on its own,
[separate its stack](/docs/managing-stacks/#separate-stacks); the others stay together. To keep Exceptionless from
adding the pattern again, turn its rule into a comment by putting `#` in front of it.

One source can start up to 100 stacks. After that, new kinds of message share one stack for the source, until the source
has gone 30 days without starting another. The count starts over when your stacking rules change.

Your project's [stacking rules](#stacking-rules) apply to log messages too: `parameterize` removes more variable words,
and `group` or `split` rules with a `message:`, `source:` or `level:` matcher combine or divide log stacks.

### 404 paths {#not-found-paths}

The parts of a 404 path that change from request to request become placeholders: numbers, GUIDs, emails, hashes, random
tokens and content hashes in file names. `GET /products/1234` and `GET /products/5678` share the stack
`GET /products/<n>`, and requests for an old bundle such as `/assets/index-BdSh3kQ9.js` share `/assets/index-<hash>.js`.
Paths that differ by name, such as `/wp-login.php` and `/.env`, stay separate stacks.

## How errors are stacked {#how-errors-are-stacked}

Clients send each error's stack trace as text, exactly as the runtime printed it, in `raw_stack_trace`. The server works
out the platform from the trace (or from the client's `platform` value or user agent), parses it into frames, and builds
the signature. Because all of this happens on the server, improvements don't need a client update, and every project
gets them [without losing its stacks](#when-grouping-changes).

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

To see the values that grouped a stack, use [**Grouping**](#see-why-events-were-grouped).

## Stacking rules {#stacking-rules}

Most projects never need a rule: [merging two stacks](/docs/managing-stacks/#merge-stacks) is enough to keep them
together. Add a rule to change how a whole kind of error or log is grouped. Rules decide which frames are your code,
which error types and codes matter, and which events share a stack. Find them on the project's **Settings** page under
**Stacking** > **Stacking Rules**. They affect new events.

Write one rule per line: matchers, `->`, then an action.

```text
# Frames: mark code as yours or as library code.
path:**/legacy-vendor/** -> library
namespace:Acme.Plugins -> app

# Grouping: put matching errors in one stack, or give them stacks of their own.
type:System.TimeoutException message:"*upstream*" -> group upstream-timeout
type:*HttpRequestException -> split http
source:Acme.Auth message:"Customer * signed in" -> group sign-ins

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
| `source:`     | The source of a log message, such as its logger category. Only for `group` and `split` rules.                                          |
| `level:`      | The level of a log message, such as `level:warn,error`. Only for `group` and `split` rules. `level:""` matches messages without one.   |
| `property:`   | An error property holding a code, such as `property:ErrorCode`.                                                                        |
| `value:`      | Which codes count, for `code` and `message` rules: `property:code value:E* -> code Code`.                                              |
| `submission:` | How the client submitted the error, such as `submission:$exceptionHandler`.                                                            |
| `data:`       | The event data key that holds a component stack, for `component` rules.                                                                |

### Actions {#rule-actions}

| Action                     | Uses                                     | What it does                                                                                                    |
| -------------------------- | ---------------------------------------- | --------------------------------------------------------------------------------------------------------------- |
| `app`                      | frame matchers                           | Matching frames are your code and can be the stacking target.                                                   |
| `library`                  | frame matchers                           | Matching frames are skipped when looking for your code.                                                         |
| `unwrap`                   | `type:`                                  | The error takes its type from the error it wraps.                                                               |
| `use-wrapper`              | `type:`                                  | A refused connection or similar takes its type (and location, if no frame is yours) from the error wrapping it. |
| `include-message`          | `type:`                                  | The message is part of the signature, for types that carry nothing but their message.                           |
| `code <Key>`               | `type:`, `message:`, `property:`         | Adds a code, from a property or a `{code}` in the message, to the signature as `<Key>`.                         |
| `message "<text>"`         | `message:` and more                      | Uses this text as the message in the signature. `{code}` puts back the captured code.                           |
| `group <key>`              | `type:`, `message:`, `source:`, `level:` | Every matching event goes into one stack for the key.                                                           |
| `split <key>`              | `type:`, `message:`, `source:`, `level:` | Keeps the usual signature and adds the key, so matching events get stacks of their own.                         |
| `parameterize "<pattern>"` | optional `type:`                         | Removes a variable part from messages: `*` marks it, so `"tenant *"` turns `tenant acme` into `tenant <param>`. |
| `component`                | one `data:` key                          | When no frame is your code, stacks by the first component in that component stack.                              |

`group` and `split` rules also look at the errors inside an aggregate error. When it has several, a `group` rule applies
only when every one of them matches, so an unrelated error isn't hidden in the group, and a `split` rule applies when
any of them matches. A rule that matches the aggregate itself always applies.

A `*` in a `parameterize` pattern stops at a space or at the character after it in the pattern, so `order-*-failed`
matches `order-1234-failed`.

### Built-in rules {#built-in-rules}

Exceptionless ships rules for each platform and the frameworks on it: .NET, ASP.NET Core, Entity Framework, Hangfire,
Polly, Unity; Spring, Hibernate, servlet containers, gRPC and Android; React, Angular, Vue, Next.js and bundlers;
Django, SQLAlchemy and AWS in Python; Rails; Laravel, Symfony, WordPress, Drupal and Magento; and more. They're listed
under **Built-in Rules**, grouped by platform and framework, with the platforms your project sends first.

- Built-in rules improve over time, and your project gets every improvement.
- Turn off a whole rule set, such as **Entity Framework Core**, or a single rule, if it groups your events the wrong
  way.
- Choose **Add a rule like this** on a rule to start one of your own from it. Yours comes first, so it only needs to
  cover what you want handled differently.

### Which rule wins {#rule-precedence}

Your rules come first, in order, then the built-in rules, then the project's [User Namespaces](#stacking-settings). The
first rule that matches a frame or an error decides, except `code` rules, which each add their own code. Frames a
platform always skips, such as compiler-generated methods, are checked after your rules and before the built-in ones. A
frame no rule matches is your code.

A project can have up to 200 rules and 10,000 characters. If your rules take too much work on one very large event, such
as many wildcards against thousands of long frames, that event is stacked without them.

### Test rules before you save {#test-rules}

Choose **Test on recent errors** to group your project's 1,000 most recent errors with the rules on the page, without
saving them. The results list the stacks that would merge or split, and how many errors each rule matched. Rules for log
messages work too, but the test doesn't count what they match. Saving runs the same test first, and asks before saving
changes that would group your recent errors differently.

## When grouping changes {#when-grouping-changes}

Grouping changes when you edit your rules, and when Exceptionless gets better at it. Either way, the stacks you have
keep going. When the next event of a known error arrives:

- **Its stack held one problem:** the stack continues, with the same link, status, history and description.
- **Two stacks turn out to be one problem:** they're merged, unless you decided differently about them, such as ignoring
  one and not the other. Then both stay as they are.
- **Its stack held several problems:** the other problems get stacks of their own. These start with the old stack's
  status, fixed version, snooze time, reference links and description. **Grouping** links back to the stack they came
  from.

None of this reports a known error as new. Log messages and 404s work a little differently, because older versions kept
one stack for everything a source logged: each kind of message starts its own stack, which stays ignored, snoozed or
discarded when the old one was.

## User namespaces {#stacking-settings}

Exceptionless tells your code from library code on its own. If it gets that wrong, list the namespaces your code is in
under **User Namespaces**, separated by commas, such as `Contoso`. Frames whose namespace starts with one of them
(`Contoso.Web` and `ContosoShared`, or only `Contoso.Web` when you write `Contoso.`) and frames with no namespace are
then your code, and frames in any other namespace are library code. Only the first 10,000 characters are used. It
applies after your rules and the built-in rules, so built-in rules, such as skipping Entity Framework's `SaveChanges` in
your `DbContext`, still apply inside your namespaces.

Projects that set **Common Methods** before 9.0 still have it: frames whose full name contains one of these values are
skipped. The setting is hidden when it's empty, and a stacking rule can do the same:

```text
function:*Assert*,*ThrowIfInvalid* -> library
```

## See why events were grouped

Open the stack, select the **Stack options** gear button next to the status button, and choose **Grouping**. The dialog
says in a sentence which events belong to the stack, and shows:

- **Merged Into This Stack**: stacks that were merged into it. Select **Separate** to bring one back.
- **Might Be the Same Problem**: stacks that look like duplicates, with the reasons. Select **Merge**, or **Different**
  to stop suggesting one. **Undo** takes either back.
- **Marked as different**: stacks you said are a different problem. Select **Suggest Again** if you changed your mind.
- **Split From**: the stack it came from, when that stack held more than one problem.
- **Stacking values**: each signature value, such as `ExceptionType` and `Method` for an error, `Type` and `Source` for
  a log, or your own key for a manually stacked event.

## Manual stacking {#manual-stacking}

Set a manual stacking key when you want to choose the grouping yourself. Every event in a project with the same key goes
to the same stack, regardless of its type, message, or stack trace. Some uses:

- Keep all errors from a new or critical feature in one stack, so you can watch them and set
  [notifications](/docs/notifications/) on it.
- Split log messages that share a source into separate stacks.
- Group events by something only your code knows, such as the tenant or the job they came from.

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
  await Exceptionless.createException(error).setManualStackingKey("order-creation", "Order creation").submit()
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

- [Stacks](/docs/managing-stacks/): fix, snooze, ignore, discard, merge, and delete stacks.
- [Releases and regressions](/docs/versioning/): what happens when a fixed stack gets a new event.
- [Event format](/docs/reference/event-format/): the `@error` and `@stack` data keys.
