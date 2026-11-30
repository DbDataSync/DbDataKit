# DbDataKit.Connections.Api.Http

The HTTP connection API, version 1 (`http/1`): `IHttpConnection`, for an HTTP API. The shipped connector opens it for a connection of kind `http`,
with that connection's sign-in (`DbDataKit.Connectors`).

| Call | What it does |
| --- | --- |
| `SendAsync(request)` | Sends a request and reads the whole response. |
| `PagesAsync(path, paging, query, resumeFrom)` | The pages of a `GET`, read one request at a time as the caller asks for each. A caller that stops after the first page has sent one request. |

A request names a path under the connection's address, such as `orders` or `v2/orders/17`. A full address (`https://other.example/x`), a
scheme-relative one (`//other.example/x`) or a path that climbs with `..` fails with `Permission`, and nothing is sent. The connection adds its
sign-in to every request, so a request never carries a key.

On every request the connection waits as the API's rate limit and `Retry-After` say, and it retries a temporary failure (429, 5xx, a network
failure, a timeout). It retries a `GET`, `HEAD`, `OPTIONS`, `PUT` or `DELETE`, and a `POST` or `PATCH` only when the request carries an
`IdempotencyKey`. A response that is still not a success fails with the code `http-<status>`: 401 is `Login`, 403 `Permission`, 404 and 410
`NotFound`, 429 `RateLimited`, 5xx `Unavailable`.

```csharp
var created = await supplier.SendAsync(HttpApiRequest.Json("POST", "orders", new { sku = "A-17", quantity = 3 }, idempotencyKey: "order-4182"));

await foreach (var page in supplier.PagesAsync("orders", new HttpCursorPaging { ItemsPath = "items" }, resumeFrom: progress.Cursor))
{
    foreach (var item in page.Items) { /* each item is a JsonElement */ }
    progress.Cursor = page.Resume;   // keep it, and the next run continues after this page
}
```

Three paging styles are in version 1. `HttpOffsetPaging` sends `?offset=N&limit=M`, and the last page is the short one. `HttpCursorPaging` reads
the next cursor from the page's body. `HttpLinkHeaderPaging` follows the `Link` header's `rel="next"`, and a link to another origin is refused.
