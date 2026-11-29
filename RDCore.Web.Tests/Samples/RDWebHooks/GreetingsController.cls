VERSION 1.0 CLASS
BEGIN
  MultiUse = -1  'True
END
Attribute VB_Name = "GreetingsController"
Attribute VB_GlobalNameSpace = False
Attribute VB_Creatable = False
Attribute VB_PredeclaredId = False
Attribute VB_Exposed = False
'@Controller("api/greetings")
'@ModuleDescription("The only controller of the hooks tests: its hooks are all the program has that the dispatch needs, as its action returns a String.")
Option Explicit
Implements RDWeb.IController
Implements RDWeb.IRequestHook
Implements RDWeb.IErrorHook

'@Description("Greets the route's name: nobody is a run-time error 5, which the error hook answers.")
'@HttpGet("{name}")
Public Function Greet(ByVal name As String) As String
    If name = "nobody" Then Err.Raise 5, "GreetingsController.Greet", "Nobody has no name."
    Greet = "Hello, " & name & "."
End Function

Private Function IRequestHook_OnRequest(ByVal request As RDWeb.RequestContext) As RDWeb.Result
    If request.Header("X-Client") = vbNullString Then Set IRequestHook_OnRequest = RDWeb.Results.BadRequest("X-Client is missing.")
End Function

Private Function IErrorHook_OnError(ByVal request As RDWeb.RequestContext, ByVal number As Long, ByVal description As String) As RDWeb.Result
    Set IErrorHook_OnError = RDWeb.Results.Status(422, "Error " & CStr(number) & ": " & description)
End Function
