

/* this ALWAYS GENERATED file contains the definitions for the interfaces */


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


/* verify that the <rpcndr.h> version is high enough to compile this file*/
#ifndef __REQUIRED_RPCNDR_H_VERSION__
#define __REQUIRED_RPCNDR_H_VERSION__ 475
#endif

#include "rpc.h"
#include "rpcndr.h"

#ifndef __RPCNDR_H_VERSION__
#error this stub requires an updated version of <rpcndr.h>
#endif /* __RPCNDR_H_VERSION__ */

#ifndef COM_NO_WINDOWS_H
#include "windows.h"
#include "ole2.h"
#endif /*COM_NO_WINDOWS_H*/

#ifndef __KikiTbSvc_h__
#define __KikiTbSvc_h__

#if defined(_MSC_VER) && (_MSC_VER >= 1020)
#pragma once
#endif

#ifndef DECLSPEC_XFGVIRT
#if defined(_CONTROL_FLOW_GUARD_XFG)
#define DECLSPEC_XFGVIRT(base, func) __declspec(xfg_virtual(base, func))
#else
#define DECLSPEC_XFGVIRT(base, func)
#endif
#endif

/* Forward Declarations */ 

#ifndef __ITaskbarAppearanceService_FWD_DEFINED__
#define __ITaskbarAppearanceService_FWD_DEFINED__
typedef interface ITaskbarAppearanceService ITaskbarAppearanceService;

#endif 	/* __ITaskbarAppearanceService_FWD_DEFINED__ */


#ifndef __IVersionedApi_FWD_DEFINED__
#define __IVersionedApi_FWD_DEFINED__
typedef interface IVersionedApi IVersionedApi;

#endif 	/* __IVersionedApi_FWD_DEFINED__ */


#ifndef __TaskbarAppearanceService_FWD_DEFINED__
#define __TaskbarAppearanceService_FWD_DEFINED__

#ifdef __cplusplus
typedef class TaskbarAppearanceService TaskbarAppearanceService;
#else
typedef struct TaskbarAppearanceService TaskbarAppearanceService;
#endif /* __cplusplus */

#endif 	/* __TaskbarAppearanceService_FWD_DEFINED__ */


/* header files for imported files */
#include "oaidl.h"
#include "ocidl.h"

#ifdef __cplusplus
extern "C"{
#endif 


#ifndef __ITaskbarAppearanceService_INTERFACE_DEFINED__
#define __ITaskbarAppearanceService_INTERFACE_DEFINED__

/* interface ITaskbarAppearanceService */
/* [unique][uuid][object] */ 


EXTERN_C const IID IID_ITaskbarAppearanceService;

#if defined(__cplusplus) && !defined(CINTERFACE)
    
    MIDL_INTERFACE("5bcf9150-c28a-4ef2-913c-4c3ea2f5ead0")
    ITaskbarAppearanceService : public IUnknown
    {
    public:
        virtual HRESULT STDMETHODCALLTYPE SetTaskbarAppearance( 
            /* [in] */ HWND taskbar,
            /* [in] */ int brush,
            /* [in] */ UINT color) = 0;
        
        virtual HRESULT STDMETHODCALLTYPE SetTaskbarBlur( 
            /* [in] */ HWND taskbar,
            /* [in] */ UINT color,
            /* [in] */ FLOAT blurAmount) = 0;
        
        virtual HRESULT STDMETHODCALLTYPE ReturnTaskbarToDefaultAppearance( 
            /* [in] */ HWND taskbar) = 0;
        
        virtual HRESULT STDMETHODCALLTYPE SetTaskbarBorderVisibility( 
            /* [in] */ HWND taskbar,
            /* [in] */ BOOL visible) = 0;
        
        virtual HRESULT STDMETHODCALLTYPE RestoreAllTaskbarsToDefault( void) = 0;
        
        virtual HRESULT STDMETHODCALLTYPE RestoreAllTaskbarsToDefaultWhenProcessDies( 
            /* [in] */ DWORD pid) = 0;
        
    };
    
    
#else 	/* C style interface */

    typedef struct ITaskbarAppearanceServiceVtbl
    {
        BEGIN_INTERFACE
        
        DECLSPEC_XFGVIRT(IUnknown, QueryInterface)
        HRESULT ( STDMETHODCALLTYPE *QueryInterface )( 
            ITaskbarAppearanceService * This,
            /* [in] */ REFIID riid,
            /* [annotation][iid_is][out] */ 
            _COM_Outptr_  void **ppvObject);
        
        DECLSPEC_XFGVIRT(IUnknown, AddRef)
        ULONG ( STDMETHODCALLTYPE *AddRef )( 
            ITaskbarAppearanceService * This);
        
        DECLSPEC_XFGVIRT(IUnknown, Release)
        ULONG ( STDMETHODCALLTYPE *Release )( 
            ITaskbarAppearanceService * This);
        
        DECLSPEC_XFGVIRT(ITaskbarAppearanceService, SetTaskbarAppearance)
        HRESULT ( STDMETHODCALLTYPE *SetTaskbarAppearance )( 
            ITaskbarAppearanceService * This,
            /* [in] */ HWND taskbar,
            /* [in] */ int brush,
            /* [in] */ UINT color);
        
        DECLSPEC_XFGVIRT(ITaskbarAppearanceService, SetTaskbarBlur)
        HRESULT ( STDMETHODCALLTYPE *SetTaskbarBlur )( 
            ITaskbarAppearanceService * This,
            /* [in] */ HWND taskbar,
            /* [in] */ UINT color,
            /* [in] */ FLOAT blurAmount);
        
        DECLSPEC_XFGVIRT(ITaskbarAppearanceService, ReturnTaskbarToDefaultAppearance)
        HRESULT ( STDMETHODCALLTYPE *ReturnTaskbarToDefaultAppearance )( 
            ITaskbarAppearanceService * This,
            /* [in] */ HWND taskbar);
        
        DECLSPEC_XFGVIRT(ITaskbarAppearanceService, SetTaskbarBorderVisibility)
        HRESULT ( STDMETHODCALLTYPE *SetTaskbarBorderVisibility )( 
            ITaskbarAppearanceService * This,
            /* [in] */ HWND taskbar,
            /* [in] */ BOOL visible);
        
        DECLSPEC_XFGVIRT(ITaskbarAppearanceService, RestoreAllTaskbarsToDefault)
        HRESULT ( STDMETHODCALLTYPE *RestoreAllTaskbarsToDefault )( 
            ITaskbarAppearanceService * This);
        
        DECLSPEC_XFGVIRT(ITaskbarAppearanceService, RestoreAllTaskbarsToDefaultWhenProcessDies)
        HRESULT ( STDMETHODCALLTYPE *RestoreAllTaskbarsToDefaultWhenProcessDies )( 
            ITaskbarAppearanceService * This,
            /* [in] */ DWORD pid);
        
        END_INTERFACE
    } ITaskbarAppearanceServiceVtbl;

    interface ITaskbarAppearanceService
    {
        CONST_VTBL struct ITaskbarAppearanceServiceVtbl *lpVtbl;
    };

    

#ifdef COBJMACROS


#define ITaskbarAppearanceService_QueryInterface(This,riid,ppvObject)	\
    ( (This)->lpVtbl -> QueryInterface(This,riid,ppvObject) ) 

#define ITaskbarAppearanceService_AddRef(This)	\
    ( (This)->lpVtbl -> AddRef(This) ) 

#define ITaskbarAppearanceService_Release(This)	\
    ( (This)->lpVtbl -> Release(This) ) 


#define ITaskbarAppearanceService_SetTaskbarAppearance(This,taskbar,brush,color)	\
    ( (This)->lpVtbl -> SetTaskbarAppearance(This,taskbar,brush,color) ) 

#define ITaskbarAppearanceService_SetTaskbarBlur(This,taskbar,color,blurAmount)	\
    ( (This)->lpVtbl -> SetTaskbarBlur(This,taskbar,color,blurAmount) ) 

#define ITaskbarAppearanceService_ReturnTaskbarToDefaultAppearance(This,taskbar)	\
    ( (This)->lpVtbl -> ReturnTaskbarToDefaultAppearance(This,taskbar) ) 

#define ITaskbarAppearanceService_SetTaskbarBorderVisibility(This,taskbar,visible)	\
    ( (This)->lpVtbl -> SetTaskbarBorderVisibility(This,taskbar,visible) ) 

#define ITaskbarAppearanceService_RestoreAllTaskbarsToDefault(This)	\
    ( (This)->lpVtbl -> RestoreAllTaskbarsToDefault(This) ) 

#define ITaskbarAppearanceService_RestoreAllTaskbarsToDefaultWhenProcessDies(This,pid)	\
    ( (This)->lpVtbl -> RestoreAllTaskbarsToDefaultWhenProcessDies(This,pid) ) 

#endif /* COBJMACROS */


#endif 	/* C style interface */




#endif 	/* __ITaskbarAppearanceService_INTERFACE_DEFINED__ */


#ifndef __IVersionedApi_INTERFACE_DEFINED__
#define __IVersionedApi_INTERFACE_DEFINED__

/* interface IVersionedApi */
/* [unique][uuid][object] */ 


EXTERN_C const IID IID_IVersionedApi;

#if defined(__cplusplus) && !defined(CINTERFACE)
    
    MIDL_INTERFACE("7439a25f-6505-4361-abb2-dc2fa9f3a22a")
    IVersionedApi : public IUnknown
    {
    public:
        virtual HRESULT STDMETHODCALLTYPE GetVersion( 
            /* [out] */ DWORD *apiVersion) = 0;
        
    };
    
    
#else 	/* C style interface */

    typedef struct IVersionedApiVtbl
    {
        BEGIN_INTERFACE
        
        DECLSPEC_XFGVIRT(IUnknown, QueryInterface)
        HRESULT ( STDMETHODCALLTYPE *QueryInterface )( 
            IVersionedApi * This,
            /* [in] */ REFIID riid,
            /* [annotation][iid_is][out] */ 
            _COM_Outptr_  void **ppvObject);
        
        DECLSPEC_XFGVIRT(IUnknown, AddRef)
        ULONG ( STDMETHODCALLTYPE *AddRef )( 
            IVersionedApi * This);
        
        DECLSPEC_XFGVIRT(IUnknown, Release)
        ULONG ( STDMETHODCALLTYPE *Release )( 
            IVersionedApi * This);
        
        DECLSPEC_XFGVIRT(IVersionedApi, GetVersion)
        HRESULT ( STDMETHODCALLTYPE *GetVersion )( 
            IVersionedApi * This,
            /* [out] */ DWORD *apiVersion);
        
        END_INTERFACE
    } IVersionedApiVtbl;

    interface IVersionedApi
    {
        CONST_VTBL struct IVersionedApiVtbl *lpVtbl;
    };

    

#ifdef COBJMACROS


#define IVersionedApi_QueryInterface(This,riid,ppvObject)	\
    ( (This)->lpVtbl -> QueryInterface(This,riid,ppvObject) ) 

#define IVersionedApi_AddRef(This)	\
    ( (This)->lpVtbl -> AddRef(This) ) 

#define IVersionedApi_Release(This)	\
    ( (This)->lpVtbl -> Release(This) ) 


#define IVersionedApi_GetVersion(This,apiVersion)	\
    ( (This)->lpVtbl -> GetVersion(This,apiVersion) ) 

#endif /* COBJMACROS */


#endif 	/* C style interface */




#endif 	/* __IVersionedApi_INTERFACE_DEFINED__ */



#ifndef __KikiTbLibrary_LIBRARY_DEFINED__
#define __KikiTbLibrary_LIBRARY_DEFINED__

/* library KikiTbLibrary */
/* [version][uuid] */ 


EXTERN_C const IID LIBID_KikiTbLibrary;

EXTERN_C const CLSID CLSID_TaskbarAppearanceService;

#ifdef __cplusplus

class DECLSPEC_UUID("50e9ab23-97b4-4dba-8f44-5cd342f30b78")
TaskbarAppearanceService;
#endif
#endif /* __KikiTbLibrary_LIBRARY_DEFINED__ */

/* Additional Prototypes for ALL interfaces */

unsigned long             __RPC_USER  HWND_UserSize(     unsigned long *, unsigned long            , HWND * ); 
unsigned char * __RPC_USER  HWND_UserMarshal(  unsigned long *, unsigned char *, HWND * ); 
unsigned char * __RPC_USER  HWND_UserUnmarshal(unsigned long *, unsigned char *, HWND * ); 
void                      __RPC_USER  HWND_UserFree(     unsigned long *, HWND * ); 

/* end of Additional Prototypes */

#ifdef __cplusplus
}
#endif

#endif


