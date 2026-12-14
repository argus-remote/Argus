// WinForms implicitly imports System.Windows.Forms, which also defines a Message type.
// Every protocol message in this project means the shared wire envelope.
global using Message = RemoteAdmin.Shared.Message;
