# Read-only: LoadTypeLibEx(REGKIND_NONE) parses type metadata without registering
# the library or creating an iTunes COM application instance.
param([string]$Path = 'C:\Program Files\iTunes\iTunes.exe')
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
public static class ReadOnlyTypeLibrary {
 [DllImport("oleaut32.dll", CharSet=CharSet.Unicode, PreserveSig=false)]
 static extern void LoadTypeLibEx(string path, int regkind, out ITypeLib library);
 public static List<object> Inspect(string path) {
  ITypeLib lib; LoadTypeLibEx(path, 2, out lib);
  var result = new List<object>();
  try {
   for (int i=0; i<lib.GetTypeInfoCount(); i++) {
    ITypeInfo info; lib.GetTypeInfo(i,out info);
    string name, doc, help; int context;
    info.GetDocumentation(-1,out name,out doc,out context,out help);
    if (!(name.Contains("Track") || name.Contains("Playlist") || name.Contains("Encoder") || name == "IiTunes")) { Marshal.ReleaseComObject(info); continue; }
    IntPtr attrPtr; info.GetTypeAttr(out attrPtr);
    var attr = Marshal.PtrToStructure<TYPEATTR>(attrPtr);
    var members = new List<object>();
    for(int j=0;j<attr.cFuncs;j++) {
     IntPtr ptr; info.GetFuncDesc(j,out ptr);
     try {
      var fun=Marshal.PtrToStructure<FUNCDESC>(ptr);
      var names=new string[fun.cParams+1]; int count;
      info.GetNames(fun.memid,names,names.Length,out count);
      string memberName, memberDoc, memberHelp; int memberContext;
      info.GetDocumentation(fun.memid,out memberName,out memberDoc,out memberContext,out memberHelp);
      members.Add(new {Name=memberName,Documentation=memberDoc,InvokeKind=fun.invkind.ToString(),MemberId=fun.memid,ParameterNames=names,ParameterCount=fun.cParams});
     } finally {info.ReleaseFuncDesc(ptr);}
    }
    info.ReleaseTypeAttr(attrPtr);
    result.Add(new {Name=name,Documentation=doc,Guid=attr.guid,Kind=attr.typekind.ToString(),Members=members});
    Marshal.ReleaseComObject(info);
   }
  } finally { Marshal.ReleaseComObject(lib); }
  return result;
 }
}
'@
[ReadOnlyTypeLibrary]::Inspect($Path) | ConvertTo-Json -Depth 9
