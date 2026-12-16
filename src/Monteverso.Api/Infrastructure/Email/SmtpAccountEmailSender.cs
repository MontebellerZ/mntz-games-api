using System.Text.Encodings.Web;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;
using Monteverso.Platform.Accounts;

namespace Monteverso.Infrastructure.Email;

internal sealed class EmailOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public bool UseSsl { get; set; }
    public string UserName { get; set; } = "";
    public string Password { get; set; } = "";
    public string FromAddress { get; set; } = "";
    public string SenderName { get; set; } = "";
}

internal sealed class SmtpAccountEmailSender(IOptions<EmailOptions> settings) : IAccountEmailSender
{
    private sealed record EmailContent(string Title, string Heading, string Description, string CodeLabel, string Button, string Note);

    public async Task SendAsync(string recipient, AccountEmailKind kind, string code, Uri link, CancellationToken cancellationToken)
    {
        var options = settings.Value;
        var content = kind switch
        {
            AccountEmailKind.Confirmation => new EmailContent(
                "Confirme seu email",
                "Estamos quase lá!",
                "Digite o código abaixo no Monteverso para ativar sua conta e começar a jogar.",
                "Seu código de confirmação",
                "Confirmar meu email",
                "Se você não criou uma conta no Monteverso, pode ignorar esta mensagem."),
            AccountEmailKind.PasswordReset => new EmailContent(
                "Redefina sua senha",
                "Vamos atualizar sua senha",
                "Recebemos um pedido para redefinir a senha da sua conta Monteverso. Digite o código abaixo no site para escolher uma nova senha.",
                "Seu código de redefinição",
                "Redefinir minha senha",
                "Se você não solicitou a redefinição, ignore esta mensagem. Sua senha atual continuará a mesma."),
            AccountEmailKind.EmailChange => new EmailContent(
                "Confirme seu novo email",
                "Confirme o novo endereço",
                "Recebemos um pedido para usar este endereço como o email da sua conta Monteverso. Digite o código abaixo no site para confirmar a troca.",
                "Seu código de confirmação",
                "Confirmar novo email",
                "Se você não pediu esta troca, ignore esta mensagem. Nada será alterado."),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Tipo de email não suportado.")
        };
        var minutes = (int)AccountChallengeService.Lifetime.TotalMinutes;
        var validity = $"O código e o botão valem por {minutes} minutos e só podem ser usados uma vez. Se você pediu mais de um email, use o mais recente.";
        const string warning = "Nunca compartilhe este código. A equipe Monteverso nunca vai pedir seu código.";
        var safeLink = HtmlEncoder.Default.Encode(link.AbsoluteUri);
        var safeCode = HtmlEncoder.Default.Encode(code);
        var safeTitle = HtmlEncoder.Default.Encode(content.Title);
        var safeHeading = HtmlEncoder.Default.Encode(content.Heading);
        var safeDescription = HtmlEncoder.Default.Encode(content.Description);
        var safeCodeLabel = HtmlEncoder.Default.Encode(content.CodeLabel);
        var safeButton = HtmlEncoder.Default.Encode(content.Button);
        var safeValidity = HtmlEncoder.Default.Encode(validity);
        var safeWarning = HtmlEncoder.Default.Encode(warning);
        var safeNote = HtmlEncoder.Default.Encode(content.Note);

        using var message = new MimeMessage();
        message.From.Add(new MailboxAddress(options.SenderName, options.FromAddress));
        message.To.Add(new MailboxAddress("", recipient));
        message.Subject = $"{content.Title} no Monteverso";
        message.Body = new BodyBuilder
        {
            TextBody = $"""
                MONTEVERSO

                {content.Heading}

                {content.Description}

                {content.CodeLabel}: {code}

                {validity}

                {warning}

                {content.Note}
                """,
            HtmlBody = $"""
                <!doctype html>
                <html lang="pt-BR">
                  <head>
                    <meta charset="utf-8">
                    <meta name="viewport" content="width=device-width, initial-scale=1">
                    <meta name="color-scheme" content="light">
                    <title>{safeTitle} · Monteverso</title>
                  </head>
                  <body style="margin:0;padding:0;background-color:#f5f6ef;font-family:Arial,Helvetica,sans-serif;color:#173b36;">
                    <div style="display:none;max-height:0;overflow:hidden;opacity:0;">{safeDescription}</div>
                    <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="background-color:#f5f6ef;">
                      <tr>
                        <td align="center" style="padding:36px 16px;">
                          <table role="presentation" width="600" cellspacing="0" cellpadding="0" border="0" style="width:100%;max-width:600px;">
                            <tr>
                              <td style="padding:0 0 18px;text-align:center;">
                                <span style="font-size:22px;font-weight:700;letter-spacing:-.7px;color:#0b2d2b;">Monteverso</span>
                              </td>
                            </tr>
                            <tr>
                              <td style="padding:36px 40px 32px;background-color:#ffffff;border:1px solid #e1e6dc;border-radius:16px;">
                                <p style="margin:0 0 10px;color:#527569;font-size:12px;font-weight:700;letter-spacing:2px;text-transform:uppercase;">Sua conta Monteverso</p>
                                <h1 style="margin:0 0 16px;color:#0b2d2b;font-size:28px;line-height:1.25;">{safeHeading}</h1>
                                <p style="margin:0 0 24px;color:#4a625b;font-size:16px;line-height:1.65;">{safeDescription}</p>
                                <table role="presentation" width="100%" cellspacing="0" cellpadding="0" border="0" style="margin:0 0 24px;">
                                  <tr>
                                    <td align="center" style="padding:20px 16px;background-color:#f1f5ee;border:1px solid #dce5d8;border-radius:12px;">
                                      <p style="margin:0 0 8px;color:#527569;font-size:12px;font-weight:700;letter-spacing:1.5px;text-transform:uppercase;">{safeCodeLabel}</p>
                                      <p style="margin:0;color:#0b2d2b;font-family:'Courier New',Courier,monospace;font-size:36px;font-weight:700;letter-spacing:10px;line-height:1.2;padding-left:10px;">{safeCode}</p>
                                    </td>
                                  </tr>
                                </table>
                                <p style="margin:0 0 14px;color:#667970;font-size:14px;line-height:1.6;text-align:center;">Ou, se preferir, use o botão:</p>
                                <table role="presentation" cellspacing="0" cellpadding="0" border="0" style="margin:0 auto 28px;">
                                  <tr>
                                    <td align="center" style="border-radius:8px;background-color:#f6b73c;">
                                      <a href="{safeLink}" style="display:inline-block;padding:15px 26px;color:#173b36;font-size:15px;font-weight:700;line-height:1.2;text-decoration:none;">{safeButton}</a>
                                    </td>
                                  </tr>
                                </table>
                                <p style="margin:0 0 8px;color:#667970;font-size:13px;line-height:1.6;">{safeValidity}</p>
                                <p style="margin:0;color:#8a4b12;font-size:13px;font-weight:700;line-height:1.6;">{safeWarning}</p>
                              </td>
                            </tr>
                            <tr>
                              <td style="padding:20px 16px 0;text-align:center;">
                                <p style="margin:0 0 8px;color:#526960;font-size:13px;line-height:1.6;">{safeNote}</p>
                                <p style="margin:0;color:#829087;font-size:12px;line-height:1.6;">Esta é uma mensagem automática. Não é necessário responder.</p>
                                <p style="margin:12px 0 0;color:#829087;font-size:12px;">Monteverso · Seu universo de jogos.</p>
                              </td>
                            </tr>
                          </table>
                        </td>
                      </tr>
                    </table>
                  </body>
                </html>
                """
        }.ToMessageBody();

        using var client = new SmtpClient();
        var tls = options.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls;
        await client.ConnectAsync(options.Host, options.Port, tls, cancellationToken);
        await client.AuthenticateAsync(options.UserName, options.Password, cancellationToken);
        await client.SendAsync(message, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
    }
}
