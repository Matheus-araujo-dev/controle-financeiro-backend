using Xunit;

// Integração roda contra um PostgreSQL real, com um banco criado e destruído por fábrica de teste.
// CREATE/DROP DATABASE em paralelo gera contenção e timeouts no servidor; as coleções rodam em
// sequência para estabilidade (o custo de tempo é aceitável num gate de cobertura).
[assembly: CollectionBehavior(DisableTestParallelization = true)]
