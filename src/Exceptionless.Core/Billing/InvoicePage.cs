namespace Exceptionless.Core.Billing;

/// <summary>
/// One page of invoices. <see cref="HasMore"/> describes the direction being paged.
/// </summary>
public sealed record InvoicePage(IReadOnlyCollection<Stripe.Invoice> Invoices, bool HasMore);
