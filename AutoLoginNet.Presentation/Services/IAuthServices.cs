using AutoLoginNet.Auth;
using AutoLoginNet.Credentials;

using AutoLoginNet.Services;

namespace AutoLoginNet.Presentation.Services;

/// <summary>认证相关服务：凭据存储、登录、注销。</summary>
public interface IAuthServices
{
    ICredentialStore CredentialStore { get; }

    IAuthenticator Authenticator { get; }

    ILoginService LoginService { get; }

    ILogoutService LogoutService { get; }
}
