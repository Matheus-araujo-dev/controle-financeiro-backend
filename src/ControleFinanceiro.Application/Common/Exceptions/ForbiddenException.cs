namespace ControleFinanceiro.Application.Common.Exceptions;

/// <summary>
/// O usuário está autenticado, mas não pode executar a ação (papel insuficiente, credencial de
/// integração em rota de usuário...). Vira 403 <c>FORBIDDEN</c>, não 400 de validação (CC-09).
/// </summary>
public sealed class ForbiddenException(string message) : Exception(message);
