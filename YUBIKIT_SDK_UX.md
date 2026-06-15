# YubiKit SDK UX Assessment

This assessment is based on building the TUI credential manager against the YubiKit 2.0 preview packages.

## Summary

The SDK feels strongest when used for narrow, app-specific operations: create an OATH credential, generate a PIV key, or perform a WebAuthn registration. Those workflows are reasonably direct once the relevant session is created.

The SDK feels more complex when building a unified manager across OATH, PIV, FIDO/WebAuthn, transport state, device metadata, and live attach/detach behavior. The primitives are there, but the application has to provide a lot of orchestration and product-level interpretation.

## Device Discovery

`YubiKeyManager` is the right discovery surface for this app.

The lower-level `IFindYubiKeys` / `FindYubiKeys.Create()` path works for one-shot polling, but it misses the lifecycle affordances a live UI wants. `YubiKeyManager` exposes:

```csharp
YubiKeyManager.FindAllAsync(...)
YubiKeyManager.DeviceChanges
YubiKeyManager.StartMonitoring(...)
YubiKeyManager.StopMonitoring()
YubiKeyManager.Shutdown()
YubiKeyManager.IsMonitoring
```

That makes it a better fit for a TUI because the app can react to insert/remove events instead of relying only on periodic refresh. We still keep periodic refresh as a fallback, but device-change events now mark the inventory dirty immediately.

Discovery is not just "set it up once" for a live manager. The app still has to reconcile:

- devices appearing and disappearing
- preserving the selected device
- refreshing cached metadata only when needed
- pruning stale cache entries
- deciding when credential catalogs need a hardware read
- translating discovery failures into useful UI status

The manager improves the discovery lifecycle, but the app still owns the unified inventory model.

## Preview Package Surface

The current dependencies are preview packages:

```xml
Yubico.YubiKit.Management 2.0.0-preview.1003
Yubico.YubiKit.Oath       2.0.0-preview.1003
Yubico.YubiKit.Piv        2.0.0-preview.1003
Yubico.YubiKit.WebAuthn   2.0.0-preview.1003
```

That does not mean the SDK is buggy. It means the API should not be assumed to be final. Preview APIs can still change names, signatures, namespaces, object shapes, and behavior before a stable release.

The practical UX impact is that examples and docs may lag the package shape, and broad app code should isolate SDK-facing calls behind local abstractions so package updates are easier to absorb.

## Error Handling

The SDK's failures are hardware-shaped: many errors are caused by physical device state or protocol state rather than ordinary software validation.

Examples:

- no key inserted
- key removed mid-operation
- wrong PIN or management key
- PIN retries exhausted
- touch required or timed out
- applet unavailable over the current transport
- device busy in another process
- unsupported firmware feature or algorithm
- WebAuthn relying-party or resident-key constraints

The SDK exposes the failure, but the product still has to translate it into workflow language. A credential manager needs to distinguish "insert a key", "unlock this applet", "touch your YubiKey", "wrong PIN", and "this key does not support that operation".

## Overall Read

The SDK is straightforward for narrow tasks and more demanding for unified tools.

For this app:

- OATH and PIV operations are relatively direct.
- WebAuthn setup has more required ceremony because the protocol itself is more structured.
- `YubiKeyManager` gives a better discovery lifecycle than raw finder polling.
- The application still needs a normalization layer for credentials, device snapshots, cache state, and user-facing errors.

The best architecture is to keep YubiKit calls isolated in vertical slices: inventory/discovery, OATH, PIV, FIDO/WebAuthn, and error translation.
