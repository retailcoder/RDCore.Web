using RDCore.SDK.Extensibility.Libraries;
using RDCore.SDK.Model.Errors;
using RDCore.SDK.Model.Symbols;
using RDCore.SDK.Model.Symbols.Abstract;
using RDCore.SDK.Model.Symbols.VBProject;
using RDCore.SDK.Model.Types;
using RDCore.SDK.Model.Types.Abstract;
using RDCore.SDK.Model.Types.Complex;
using RDCore.SDK.Model.Values;
using RDCore.SDK.Model.Values.Abstract;
using RDCore.SDK.Model.Values.Bindings;
using RDCore.SDK.Model.Values.Intrinsic;
using RDCore.SDK.Model.Values.Runtime;
using RDCore.SDK.Runtime.Abstract.Execution;
using RDCore.SDK.Runtime.Shared;

namespace RDCore.Web.Runtime;

/// <summary>
/// Runs the calls of the RDWeb library in one runtime session: its modules <c>Results</c>, <c>Requests</c> and <c>Startup</c>, and the members of the
/// objects they make, each one an object of the session bound to the library's own (<see cref="ISessionExternalObjects"/>).
/// </summary>
/// <remarks>
/// A value an object holds for the program, such as a result's body, holds a reference of the session to the object it is, which is let go of when the
/// object that holds it is (<see cref="Release"/>).
/// </remarks>
internal sealed class RDWebCallProvider(IRuntimeSession session, IExtensionRuntime runtime) : IExternalCallProvider, IExternalObjectOwner
{
    internal const string Library = "RDWeb";

    // the errors RD-VBA raises for an argument a procedure does not take (5), and for a member an object does not have (438).
    private const int InvalidProcedureCall = 5;
    private const int ObjectDoesNotSupport = 438;

    private const int LeastStatusCode = 100;
    private const int GreatestStatusCode = 599;

    public bool CanDispatch(ExternalCallRequest request)
        => !request.IsCreation && request.Obtains is null
            && request.Member.GetProperty(SymbolProperties.ExternalTarget) is { } key
            && key.StartsWith(Library + ".", StringComparison.OrdinalIgnoreCase);

    public RuntimeSemanticsEvaluationResult Dispatch(ExternalCallRequest request, IRuntimeSymbolResolver resolver)
    {
        // the key is Library.Owner.Member/kind (LibrarySymbolReader.ExternalTargetOf).
        var key = request.Member.GetProperty(SymbolProperties.ExternalTarget)!;
        var slash = key.LastIndexOf('/');
        var dot = key.LastIndexOf('.', slash);
        var owner = key[(Library.Length + 1)..dot].ToUpperInvariant();
        var member = key[(dot + 1)..slash].ToUpperInvariant();
        var call = new Call(runtime, request, resolver);
        return owner switch
        {
            "RESULTS" => ResultsMember(call, member),
            "REQUESTS" => RequestsMember(call, member),
            "STARTUP" => StartupMember(call, member),
            _ => ObjectMember(call, member),
        };
    }

    public void Release(object handle)
    {
        var held = handle switch
        {
            RDWebResult result => result.Body,
            RDWebResponse response => response.Body,
            _ => null,
        };
        if (held is { Held: { } identity, Holder: { } holder })
        {
            session.ReleaseReference(identity, holder);
        }
    }

    // Results: Ok, Created, NoContent, BadRequest, Forbid, NotFound, Status and Redirect.
    private RuntimeSemanticsEvaluationResult ResultsMember(Call call, string member)
    {
        switch (member)
        {
            case "OK":
                return Made(call, 200, string.Empty, string.Empty, call.Variant(0));
            case "CREATED":
                return call.String(0) is { Length: > 0 } location
                    ? Made(call, 201, location, string.Empty, call.Variant(1))
                    : call.InvalidArgument("the location is empty");
            case "NOCONTENT":
                return Made(call, 204, string.Empty, string.Empty, null);
            case "BADREQUEST":
                return Made(call, 400, string.Empty, call.String(0), null);
            case "FORBID":
                return Made(call, 403, string.Empty, string.Empty, null);
            case "NOTFOUND":
                return Made(call, 404, string.Empty, string.Empty, null);
            case "REDIRECT":
                return call.String(0) is { Length: > 0 } url
                    ? Made(call, 302, url, string.Empty, null)
                    : call.InvalidArgument("the url is empty");
            case "STATUS":
                if (call.Long(0) is not { } code)
                {
                    return call.Failure ?? call.InvalidArgument("the code is missing");
                }

                if (code is < LeastStatusCode or > GreatestStatusCode)
                {
                    return call.InvalidArgument($"{code} is not an HTTP status code");
                }

                // the message of a 4xx or a 5xx is its problem details' detail, and that of any other status its body, when there is one.
                var message = call.String(1);
                return code >= 400
                    ? Made(call, code, string.Empty, message, null)
                    : Made(call, code, string.Empty, string.Empty, message.Length == 0 ? null : new VBStringValue(message));
            default:
                return call.NotSupported();
        }
    }

    // Requests: the request's context, from the host's request, and the response of the value an action, a filter or a hook returned.
    private RuntimeSemanticsEvaluationResult RequestsMember(Call call, string member)
    {
        switch (member)
        {
            case "CONTEXTOF":
                return Object(call, RDWebRequestContext.Of(RDWebJson.Parse(call.String(0))));
            case "RESPONSEOF":
                var value = call.Variant(0) ?? VBEmptyValue.Empty;
                return ObjectOf(value) is { } identity && Bound<RDWebResult>(identity) is { } result
                    ? Object(call, new RDWebResponse(true, result.StatusCode, result.Location, result.Detail, Hold(result.Body.Value)))
                    : Object(call, new RDWebResponse(false, 0, string.Empty, string.Empty, Hold(value)));
            default:
                return call.NotSupported();
        }
    }

    // Startup: the builder Program.Run is given, over the host's configuration, and what it recorded with it.
    private RuntimeSemanticsEvaluationResult StartupMember(Call call, string member)
    {
        switch (member)
        {
            case "CREATEBUILDER":
                return Object(call, new RDWebApplicationBuilder(RDWebConfiguration.Of(RDWebJson.Parse(call.String(0)))));
            case "RECORDED":
                return call.Object(0) is { } identity && Bound<RDWebApplicationBuilder>(identity) is { } builder
                    ? Success(new VBStringValue(builder.Recorded()))
                    : call.InvalidArgument("the builder is not one Startup.CreateBuilder made");
            default:
                return call.NotSupported();
        }
    }

    // a member of an object of the library's: the receiver is the first argument, and the member's own arguments follow it.
    private RuntimeSemanticsEvaluationResult ObjectMember(Call call, string member)
    {
        if (call.Receiver is not { } receiver || !session.ExternalObjects.TryGet(receiver, out var holder, out var handle)
            || !ReferenceEquals(holder, this))
        {
            return call.NotSupported();
        }

        return (handle, member) switch
        {
            (RDWebResult result, "STATUSCODE") => Success(new VBLongValue(result.StatusCode)),
            (RDWebResult result, "LOCATION") => Success(new VBStringValue(result.Location)),
            (RDWebResult result, "DETAIL") => Success(new VBStringValue(result.Detail)),
            (RDWebResult result, "BODY") => Success(result.Body.Value),

            (RDWebResponse response, "ISRESULT") => Success(response.IsResult ? VBBooleanValue.True : VBBooleanValue.False),
            (RDWebResponse response, "STATUSCODE") => Success(new VBLongValue(response.StatusCode)),
            (RDWebResponse response, "LOCATION") => Success(new VBStringValue(response.Location)),
            (RDWebResponse response, "DETAIL") => Success(new VBStringValue(response.Detail)),
            (RDWebResponse response, "BODY") => Success(response.Body.Value),

            (RDWebRequestContext context, "METHOD") => Success(new VBStringValue(context.Method)),
            (RDWebRequestContext context, "PATH") => Success(new VBStringValue(context.Path)),
            (RDWebRequestContext context, "USER") => Object(call, context.User),
            (RDWebRequestContext context, "HEADER") => Success(new VBStringValue(context.Header(call.String(1)))),

            (RDWebClaimsUser user, "ISAUTHENTICATED") => Success(user.IsAuthenticated ? VBBooleanValue.True : VBBooleanValue.False),
            (RDWebClaimsUser user, "NAME") => Success(new VBStringValue(user.Name)),
            (RDWebClaimsUser user, "CLAIM") => Success(new VBStringValue(user.Claim(call.String(1)))),
            (RDWebClaimsUser user, "ISINROLE") => Success(user.IsInRole(call.String(1)) ? VBBooleanValue.True : VBBooleanValue.False),

            (RDWebConfiguration configuration, "ITEM") => Success(configuration.Item(call.String(1)) is { } value
                ? new VBStringValue(value)
                : VBEmptyValue.Empty),

            (RDWebApplicationBuilder builder, "SERVICES") => Object(call, builder.Services),
            (RDWebApplicationBuilder builder, "AUTHENTICATION") => Object(call, builder.Authentication),
            (RDWebApplicationBuilder builder, "AUTHORIZATION") => Object(call, builder.Authorization),
            (RDWebApplicationBuilder builder, "CONFIGURATION") => Object(call, builder.Configuration),
            (RDWebApplicationBuilder builder, "USEFILTER") => Recorded(call, call.String(1), builder.Filters.Add),

            (RDWebServiceCollection services, "ADDTRANSIENT") => Registered(call, services, "Transient"),
            (RDWebServiceCollection services, "ADDSCOPED") => Registered(call, services, "Scoped"),
            (RDWebServiceCollection services, "ADDSINGLETON") => Registered(call, services, "Singleton"),

            (RDWebAuthenticationBuilder authentication, "OPENIDCONNECT")
                => Recorded(call, call.String(1), name => authentication.Schemes.Add(("OpenIdConnect", name))),
            (RDWebAuthenticationBuilder authentication, "COOKIES")
                => Recorded(call, call.String(1), name => authentication.Schemes.Add(("Cookies", name))),

            (RDWebAuthorizationBuilder authorization, "ADDPOLICY") => Policy(call, authorization),

            _ => call.NotSupported(),
        };
    }

    // a service is a name, the type a parameter declares, and a factory, a Module.Function: both are required.
    private static RuntimeSemanticsEvaluationResult Registered(Call call, RDWebServiceCollection services, string lifetime)
    {
        var (name, factory) = (call.String(1), call.String(2));
        if (name.Length == 0 || factory.Length == 0)
        {
            return call.InvalidArgument("a service needs a name and a factory");
        }

        services.Registrations.Add((name, lifetime, factory));
        return Success(VBVoidValue.Void);
    }

    // a policy is met by a role, a claim, or a claim of a value: a name, and a role or a claim, are required, and a value is a claim's.
    private static RuntimeSemanticsEvaluationResult Policy(Call call, RDWebAuthorizationBuilder authorization)
    {
        var (name, role, claim, value) = (call.String(1), call.String(2), call.String(3), call.String(4));
        if (name.Length == 0 || (role.Length == 0 && claim.Length == 0) || (value.Length != 0 && claim.Length == 0))
        {
            return call.InvalidArgument("a policy needs a name, and a role or a claim; a claim value needs its claim");
        }

        authorization.Policies.Add((name, role, claim, value));
        return Success(VBVoidValue.Void);
    }

    // a name the call records, which is required.
    private static RuntimeSemanticsEvaluationResult Recorded(Call call, string name, Action<string> record)
    {
        if (name.Length == 0)
        {
            return call.InvalidArgument("the name is empty");
        }

        record(name);
        return Success(VBVoidValue.Void);
    }

    private RuntimeSemanticsEvaluationResult Made(Call call, int statusCode, string location, string detail, VBTypedValue? body)
        => Object(call, new RDWebResult(statusCode, location, detail, body is null ? RDWebHeldValue.Empty : Hold(body)));

    // the object of the session that handle is: the one it is bound to already, or a new object of the class the member returns, as the composition has
    // that class now.
    private RuntimeSemanticsEvaluationResult Object(Call call, object handle)
    {
        if (session.ExternalObjects.TryFind(this, handle, out var existing))
        {
            return Success(new VBObjectValue(existing));
        }

        // a member that returns a class still being read when the library was declares a type resolved by its name when it is used.
        var classModule = call.Request.Member.ResolvedType switch
        {
            VBClassType { Symbol: var declared } => VBProjectSymbol.ResolveClass(call.Resolver, declared) ?? declared,
            VBUnresolvedType { DeclaredName: var name } => VBProjectSymbol.ResolveQualifiedType(call.Resolver, Library,
                name.StartsWith(Library + ".", StringComparison.OrdinalIgnoreCase) ? name[(Library.Length + 1)..] : name, StaticSymbol.GlobalUri)
                .Symbol as VBClassModuleSymbol,
            _ => null,
        };
        if (classModule is null)
        {
            return RuntimeSemanticsEvaluationResult.InternalError();
        }

        var identity = session.Objects.CreateObject();
        session.Symbols.CreateInstance(identity, classModule);
        session.ExternalObjects.Bind(identity, this, handle);
        return Success(new VBObjectValue(identity));
    }

    // a value an object of the library keeps: an object is held by a reference of the session's.
    private RDWebHeldValue Hold(VBTypedValue value)
    {
        var held = value is VBVariantValue variant ? variant.TypedValue : value;
        if (ObjectOf(held) is not { } identity)
        {
            return new RDWebHeldValue(held is VBMissingValue ? VBEmptyValue.Empty : held);
        }

        var holder = new ValueBindingHandle(new VBRuntimeValue<VBRuntimeObjectId>(identity));
        session.Objects.AddRef(identity, holder);
        return new RDWebHeldValue(held, identity, holder);
    }

    private T? Bound<T>(VBRuntimeObjectId identity) where T : class
        => session.ExternalObjects.TryGet(identity, out var owner, out var handle) && ReferenceEquals(owner, this) ? handle as T : null;

    private static VBRuntimeObjectId? ObjectOf(VBTypedValue value) => value switch
    {
        VBVariantValue variant => ObjectOf(variant.TypedValue),
        VBObjectValue held when !held.IsNothing() => held.Value,
        _ => null,
    };

    private static RuntimeSemanticsEvaluationResult Success(VBTypedValue value) => RuntimeSemanticsEvaluationResult.Success(value);

    // one call: its arguments, by their position among the member's parameters (the receiver, Me, is a class member's first), read as each declares
    // its type.
    private sealed class Call(IExtensionRuntime runtime, ExternalCallRequest request, IRuntimeSymbolResolver resolver)
    {
        private readonly IReadOnlyList<VBParameterSymbol> _parameters = request.Member switch
        {
            VBReturningMemberSymbol returning => returning.Parameters,
            VBProcedureMemberSymbol procedure => procedure.Parameters,
            _ => [],
        };

        public ExternalCallRequest Request => request;

        public IRuntimeSymbolResolver Resolver => resolver;

        // the error a conversion raised, once one did.
        public RuntimeSemanticsEvaluationResult? Failure { get; private set; }

        public VBRuntimeObjectId? Receiver
            => request.Arguments is [VBRuntimeValue<VBRuntimeObjectId> { StoredValue: var receiver }, ..] ? receiver : null;

        public string String(int position) => Coerced(position, VBStringType.TypeInfo) is VBStringValue text ? text.Value : string.Empty;

        public int? Long(int position) => Coerced(position, VBLongType.TypeInfo) is VBLongValue number ? number.Value : null;

        public VBRuntimeObjectId? Object(int position) => ObjectOf(Read(position) ?? VBEmptyValue.Empty);

        // a Variant argument as the value it holds; null for one that is missing.
        public VBTypedValue? Variant(int position) => Read(position) switch
        {
            null or VBMissingValue => null,
            VBVariantValue { TypedValue: VBMissingValue } => null,
            VBVariantValue variant => variant.TypedValue,
            var value => value,
        };

        public RuntimeSemanticsEvaluationResult InvalidArgument(string detail)
            => RuntimeSemanticsEvaluationResult.Error(new VBRuntimeErrorInfo(InvalidProcedureCall, request.CallSite, "Invalid procedure call or argument",
                $"{request.Describe()}: {detail}"));

        public RuntimeSemanticsEvaluationResult NotSupported()
            => RuntimeSemanticsEvaluationResult.Error(new VBRuntimeErrorInfo(ObjectDoesNotSupport, request.CallSite,
                "Object doesn't support this property or method", request.Describe()));

        // MS-VBAL §5.5.1.2: a value of another type is let-coerced to the one the parameter declares, as the caller's ByVal argument already is.
        private VBTypedValue? Coerced(int position, VBType type)
        {
            if (Read(position) is not { } value || value is VBMissingValue)
            {
                return null;
            }

            if (value.TypeInfo == type)
            {
                return value;
            }

            var coerced = runtime.LetCoerce(value, type);
            if (!coerced.IsSuccess)
            {
                Failure = coerced;
                return null;
            }

            return coerced.Result;
        }

        // MS-VBAL §5.3.1.11: an argument passed by reference is the variable, read as the parameter declares it.
        private VBTypedValue? Read(int position)
        {
            if (position >= request.Arguments.Length || position >= _parameters.Count)
            {
                return null;
            }

            var argument = request.Arguments[position];
            var declared = _parameters[position].ResolvedType;
            while (argument is VBRuntimeReference reference && resolver.TryRead(reference, declared, out var cell))
            {
                argument = cell.Value;
            }

            return declared.CreateValue(new ValueBindingHandle(argument));
        }
    }
}
