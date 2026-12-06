

/* this ALWAYS GENERATED file contains the IIDs and CLSIDs */

/* link this file in with the server and any clients */


 /* File created by MIDL compiler version 8.01.0628 */
/* at Tue Jan 19 06:14:07 2038
 */
/* Compiler settings for KikiTbSvc.idl:
    Oicf, W1, Zp8, env=Win64 (32b run), target_arch=AMD64 8.01.0628 
    protocol : dce , ms_ext, c_ext, robust
    error checks: allocation ref bounds_check enum stub_data 
    VC __declspec() decoration level: 
         __declspec(uuid()), __declspec(selectany), __declspec(novtable)
         DECLSPEC_UUID(), MIDL_INTERFACE()
*/
/* @@MIDL_FILE_HEADING(  ) */

#pragma warning( disable: 4049 )  /* more than 64k source lines */


#ifdef __cplusplus
extern "C"{
#endif 


#include <rpc.h>
#include <rpcndr.h>

#ifdef _MIDL_USE_GUIDDEF_

#ifndef INITGUID
#define INITGUID
#include <guiddef.h>
#undef INITGUID
#else
#include <guiddef.h>
#endif

#define MIDL_DEFINE_GUID(type,name,l,w1,w2,b1,b2,b3,b4,b5,b6,b7,b8) \
        DEFINE_GUID(name,l,w1,w2,b1,b2,b3,b4,b5,b6,b7,b8)

#else // !_MIDL_USE_GUIDDEF_

#ifndef __IID_DEFINED__
#define __IID_DEFINED__

typedef struct _IID
{
    unsigned long x;
    unsigned short s1;
    unsigned short s2;
    unsigned char  c[8];
} IID;

#endif // __IID_DEFINED__

#ifndef CLSID_DEFINED
#define CLSID_DEFINED
typedef IID CLSID;
#endif // CLSID_DEFINED

#define MIDL_DEFINE_GUID(type,name,l,w1,w2,b1,b2,b3,b4,b5,b6,b7,b8) \
        EXTERN_C __declspec(selectany) const type name = {l,w1,w2,{b1,b2,b3,b4,b5,b6,b7,b8}}

#endif // !_MIDL_USE_GUIDDEF_

MIDL_DEFINE_GUID(IID, IID_ITaskbarAppearanceService,0x5bcf9150,0xc28a,0x4ef2,0x91,0x3c,0x4c,0x3e,0xa2,0xf5,0xea,0xd0);


MIDL_DEFINE_GUID(IID, IID_IVersionedApi,0x7439a25f,0x6505,0x4361,0xab,0xb2,0xdc,0x2f,0xa9,0xf3,0xa2,0x2a);


MIDL_DEFINE_GUID(IID, LIBID_KikiTbLibrary,0xe22e715d,0x1c63,0x4da4,0xa4,0x45,0x78,0x69,0x53,0x30,0x31,0x1e);


MIDL_DEFINE_GUID(CLSID, CLSID_TaskbarAppearanceService,0x50e9ab23,0x97b4,0x4dba,0x8f,0x44,0x5c,0xd3,0x42,0xf3,0x0b,0x78);

#undef MIDL_DEFINE_GUID

#ifdef __cplusplus
}
#endif



