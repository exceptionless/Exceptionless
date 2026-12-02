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
  - src/Exceptionless.Core/Stacking/Rules/ProjectStackingRules.cs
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
- The stack title comes from the event that created the stack.

## Signatures by event type

| Event type                    | Signature values                                                                                                                  |
| ----------------------------- | --------------------------------------------------------------------------------------------------------------------------------- |
| Error (`error`)               | Depends on the project's [stacking version](#stacking-versions). See [How errors are stacked](#how-errors-are-stacked).           |
| Log (`log`)                   | `Type` and `Source`. The message is not included, so every message from one source, such as a logger category, goes to one stack. |
| Feature usage (`usage`)       | `Type` and `Source`, where the source is the feature name.                                                                        |
| Not found (`404`)             | `Type` and `Source`, where the source is the resource or request path, such as `GET /missing-page`.                               |
| Any other type                | `Type` and `Source`.                                                                                                              |
| Any event with a stacking key | Only the [manual stacking](#manual-stacking) values. Nothing else is used, not even the type.                                     |

## How errors are stacked {#how-errors-are-stacked}

Clients send each error's stack trace as text, exactly as the runtime printed it, in `raw_stack_trace`. The server
works out the platform from the trace (or from the client's `platform` value or user agent), parses it into frames, and
builds the signature. Because all of this happens on the server, improvements don't need a client update: they ship as
a new [stacking version](#stacking-versions) that each project upgrades to when it's ready.

The server parses .NET, JavaScript, Java (and Kotlin, Scala, Groovy and Android), Python, Go, PHP and Ruby stack
traces. Traces from other languages stack by the error type, the message and the trace's shape, with line numbers and
IDs removed.

The signature is the error type plus the place in your code where the error happened:

1. **Find your code.** Exceptionless walks from the innermost error out and takes the first frame in your app's own
   code. Frames from the runtime, frameworks, libraries and third-party scripts don't count. Each platform knows its
   own: `System.*` and `Microsoft.*`, Entity Framework, Hangfire, Polly and other common .NET libraries; `node_modules`,
   Node.js internals, React, Angular, Vue, Svelte, Next.js, bundler runtimes, vendor bundles, browser extensions and
   analytics scripts in JavaScript; the JDK, Kotlin and Android runtimes, Spring, Hibernate, servlet containers, Netty,
   Reactor, Jackson and JDBC drivers on the JVM.
2. **Name the location in a way that survives a new build.** Line and column numbers are never used.
   - .NET: the namespace, type and method, with compiler-generated names folded back into the method you wrote, so
     `OrderService.<PlaceOrderAsync>d__5.MoveNext` and the same method after a rebuild are both
     `OrderService.PlaceOrderAsync`. Lambdas and local functions stack under the method that declares them.
   - JavaScript: the function name and the script path, without the origin, query string, content hash
     (`index-BdSh3kQ9.js` becomes `index.js`) or deployment directory. The receiver Chrome prints
     (`CheckoutForm.submitOrder`) is left out, because Firefox and Safari don't print it. A frame from a source-mapped
     script uses the original file and function.
   - Java, Kotlin and Scala: the package, class and method, with lambdas, anonymous classes, Kotlin coroutines and
     Scala closures folded into the method that declares them, and Spring and Hibernate proxy classes
     (`UserService$$SpringCGLIB$$0`) folded into the class you wrote. Obfuscated Android release builds use the message
     instead, because R8 renames classes in every build.
   - Python, PHP and Ruby: the function or method and the last two parts of its file path. Go: the package and
     function, with pointer receivers and closure numbers removed.
   - A Python exception raised while handling another one is its own problem: only an explicit cause
     (`raise ... from`) is treated as the error it came from.
3. **Use the error type the developer cares about.** Wrapper exceptions such as `TargetInvocationException`,
   `AggregateException` with one child, Entity Framework's `DbUpdateException`, Java's `InvocationTargetException` and
   `ExecutionException`, and Spring's and Hibernate's data access exceptions take their type from the error they
   wrap, so a duplicate key and a deadlock behind the same save are separate stacks.
4. **Add codes that tell errors of one type apart:** a SQL error number or SQL state, an HTTP status code, a socket
   error, a Node.js error code like `ENOENT`, an Axios error code, or a React or Angular error code.
5. **Add the component** when a React error has no frame in your code: the first component in its component stack.
6. **Add the message when the location can't tell problems apart:** when the error has no stack trace, no frame in your
   code, only minified frames without a source map, or a type that carries nothing but its message, such as Go's
   `errors.New`. Ids, numbers, GUIDs, URLs, emails, IP addresses and dates are
   replaced with placeholders first, so `Order 1234 not found` and `Order 5678 not found` stack together.

An aggregate error with several children stacks with the child whose signature sorts first, so the order of the children
doesn't matter.

To see the values that grouped a stack, use [View Stacking Information](#see-why-events-were-grouped).

## Stacking rules {#stacking-rules}

Stacking rules let you change how your project's errors are stacked when the built-in rules don't fit. Add them on the
project's **Settings** page under **Error Stacking**, one rule per line. Lines starting with `#` are comments. Rules
apply to [platform-aware stacking](#stacking-versions) and affect new events only.

```text
# Frames: mark code as yours (+app) or as library code (-app). Every matcher on a line must match.
path:**/legacy-vendor/** -app
function:Acme.Shared.Guard.* -app
namespace:Acme.Plugins +app

# Grouping: errors that match go into one stack per key.
type:System.TimeoutException message:"*upstream*" -> upstream-timeout
# {{ default }} keeps the usual signature and adds the key, splitting matches into their own stacks.
type:*HttpRequestException -> {{ default }} http

# Messages: extra variable parts to remove before a message is used in a signature.
parameterize: tenant [a-z0-9-]+
```

| Matcher      | Matches                                                                                                |
| ------------ | ------------------------------------------------------------------------------------------------------ |
| `path:`      | The frame's file or script URL. `**` matches anything, `*` anything but a `/`, `?` one character.      |
| `function:`  | The frame's full name, such as `Acme.Orders.OrderService.Save` or `submitOrder`. `*` matches anything. |
| `namespace:` | The start of the frame's full name: `namespace:Acme.Plugins` matches `Acme.Plugins.Loader.Run`.        |
| `type:`      | The error type of any error in the chain, such as `System.TimeoutException`. `*` matches anything.     |
| `message:`   | That error's message, ignoring case. Quote values with spaces.                                         |

Frame rules win over every built-in rule and over **User Namespaces** and **Common Methods**. The first grouping rule
that matches is used. `parameterize:` takes a regular expression; each match is replaced with `<param>`.

## Stacking versions {#stacking-versions}

How errors are stacked is versioned, so an improvement never regroups a project's errors without warning. A project
stays on its version until someone changes it.

| Version | Name           | What it does                                                                                                                                   |
| ------- | -------------- | ---------------------------------------------------------------------------------------------------------------------------------------------- |
| 2       | Platform-aware | [How errors are stacked](#how-errors-are-stacked). New projects use this version.                                                              |
| 1       | Legacy         | The type and the first frame in a user namespace (including parameter names), or a hash of the whole stack trace text for errors sent as text. |

To change the version, open the project's **Settings** page and find **Error Stacking**. The app shows a preview first:
it restacks your 1,000 most recent errors with the new version and lists the stacks that would be combined or divided.

After a change, new errors go into stacks built with the new version, so errors you already had start new stacks.
Existing stacks and their events don't change: they keep their status, history and references and stop getting new
events. For a day after the change, new stacks don't send new error notifications. You can change back the same way.

If you're also moving your clients to sending raw stack traces, change the stacking version first. Platform-aware
stacking groups an error the same way whether a client sends parsed frames or the raw trace, and legacy stacking
doesn't.

### Legacy stacking {#legacy-stacking}

On the legacy version, Exceptionless starts at the innermost exception and walks out through the inner exceptions,
reading each stack trace from the top. The first frame that counts as your code is the stacking target:

- A frame with no namespace, as in most JavaScript stack traces, always counts as your code, even when the project has
  **User Namespaces** set.
- For frames with a namespace: if the project has **User Namespaces** set, a frame is your code when its namespace
  starts with one of them. Otherwise, any namespace that doesn't start with `System` or `Microsoft` is your code.
- Frames whose method signature contains one of the project's **Common Methods** are skipped, in either case.

When no frame qualifies, Exceptionless uses the innermost exception's target method, then its top stack frame, and
finally the exception type alone. The method value is the full method signature, including generic arguments and
parameters, so compiler-generated names (async methods, lambdas) can change between builds and start new stacks.

## Stacking settings

Besides the [stacking version](#stacking-versions), each project has two settings that change how errors are stacked.
Open the project's **Settings** page under **Project Settings** and find **Error Stacking**:

- **User Namespaces**: a comma-delimited list of the namespaces your code belongs to, such as `Contoso`. When set, only
  methods in these namespaces (and frames with no namespace) count as your code. Set it when library frames are
  becoming the stacking target. It applies to .NET errors.
- **Common Methods**: a comma-delimited list of method names that should never be stacking targets, such as `Assert` or
  `ThrowIfInvalid`. Use it for shared helpers that throw on behalf of their callers, so errors stack by the code that
  called the helper instead of all landing in one stack. When the setting is empty, `SaveChanges` overrides (platform
  stacking) or `DataContext.SubmitChanges` and `Entities.SaveChanges` (legacy stacking) are skipped; setting a value
  replaces those defaults.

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
