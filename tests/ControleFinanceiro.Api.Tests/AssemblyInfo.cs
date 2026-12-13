using Xunit;

// Cada classe de teste tem a sua fábrica e, portanto, o seu próprio banco (PostgreSQL com nome único ou
// SQLite in-memory). O schema é criado uma vez por fábrica e o reset entre testes é um TRUNCATE, então as
// classes rodam em paralelo; os testes de uma mesma classe continuam sequenciais.
[assembly: CollectionBehavior(CollectionBehavior.CollectionPerClass, DisableTestParallelization = false)]
