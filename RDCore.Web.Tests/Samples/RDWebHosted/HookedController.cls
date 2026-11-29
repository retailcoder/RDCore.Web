VERSION 1.0 CLASS
BEGIN
  MultiUse = -1  'True
END
Attribute VB_Name = "HookedController"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = False
Attribute VB_Exposed = False
'@Controller("api/hooked")
'@ModuleDescription("A controller with both hooks of RDWeb: a request with no X-Client header is refused before its action, and a run-time error is a 422.")
Option Explicit
Implements RDWeb.IController
Implements RDWeb.IRequestHook
Implements RDWeb.IErrorHook

'@Description("Divides by the route's divisor: 0 is a run-time error, which the error hook answers.")
'@HttpGet("ratio/{divisor}")
Public Function Ratio(ByVal divisor As Long) As Double
    Ratio = 1 / divisor
End Function

Private Function IRequestHook_OnRequest(ByVal request As RDWeb.RequestContext) As RDWeb.Result
    If request.Header("X-Client") = vbNullString Then Set IRequestHook_OnRequest = RDWeb.Results.BadRequest("X-Client is missing.")
End Function

Private Function IErrorHook_OnError(ByVal request As RDWeb.RequestContext, ByVal number As Long, ByVal description As String) As RDWeb.Result
    Set IErrorHook_OnError = RDWeb.Results.Status(422, "Error " & CStr(number) & " at " & request.Path & ": " & description)
End Function
