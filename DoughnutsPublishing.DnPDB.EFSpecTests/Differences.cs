using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.TestUtilities;
using Xunit;

namespace DoughnutsPublishing.DnPDB.EFSpecTests;

// Where DnPDB, or EF Core itself, does not do what the suite expects

public partial class NorthwindWhereQueryTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task Where_compare_constructed_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_constructed_equal(async));
    public override Task Where_compare_constructed_multi_value_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_constructed_multi_value_equal(async));
    public override Task Where_compare_constructed_multi_value_not_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_constructed_multi_value_not_equal(async));
    public override Task Where_compare_tuple_constructed_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_tuple_constructed_equal(async));
    public override Task Where_compare_tuple_constructed_multi_value_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_tuple_constructed_multi_value_equal(async));
    public override Task Where_compare_tuple_constructed_multi_value_not_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_tuple_constructed_multi_value_not_equal(async));
    public override Task Where_compare_tuple_create_constructed_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_tuple_create_constructed_equal(async));
    public override Task Where_compare_tuple_create_constructed_multi_value_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_tuple_create_constructed_multi_value_equal(async));
    public override Task Where_compare_tuple_create_constructed_multi_value_not_equal(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Where_compare_tuple_create_constructed_multi_value_not_equal(async));
}

public partial class NorthwindMiscellaneousQueryTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task Client_code_unknown_method(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_code_unknown_method(async));
    public override Task Client_code_using_instance_in_anonymous_type(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_code_using_instance_in_anonymous_type(async));
    public override Task Client_code_using_instance_in_static_method(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_code_using_instance_in_static_method(async));
    public override Task Client_code_using_instance_method_throws(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_code_using_instance_method_throws(async));
    public override Task Entity_equality_through_subquery_composite_key(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Entity_equality_through_subquery_composite_key(async));
    public override Task Max_on_empty_sequence_throws(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Max_on_empty_sequence_throws(async));
}

public partial class NorthwindSelectQueryTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task Correlated_collection_after_distinct_with_complex_projection_not_containing_original_identifier(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Correlated_collection_after_distinct_with_complex_projection_not_containing_original_identifier(async));
    public override Task Member_binding_after_ctor_arguments_fails_with_client_eval(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Member_binding_after_ctor_arguments_fails_with_client_eval(async));
    public override Task SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.SelectMany_with_collection_being_correlated_subquery_which_references_non_mapped_properties_from_inner_and_outer_entity(async));

    [ConditionalTheory(Skip = "Takes the first row without an order. DnPDB finds another one, through the index on CustomerID.")]
    public override Task Take_on_top_level_and_on_collection_projection_with_outer_apply(bool async) => base.Take_on_top_level_and_on_collection_projection_with_outer_apply(async);
}

public partial class NorthwindAggregateOperatorsQueryTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task Contains_with_local_anonymous_type_array_closure(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Contains_with_local_anonymous_type_array_closure(async));
    public override Task Contains_with_local_tuple_array_closure(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Contains_with_local_tuple_array_closure(async));

    // EF infers both VARCHAR(5) and VARCHAR for the values, and gives up
    public override Task Contains_with_local_enumerable_inline(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Contains_with_local_enumerable_inline(async));
    public override Task Contains_with_local_enumerable_inline_closure_mix(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Contains_with_local_enumerable_inline_closure_mix(async));
}

public partial class NorthwindSetOperationsQueryTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task Client_eval_Union_FirstOrDefault(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Client_eval_Union_FirstOrDefault(async));
}

public partial class NorthwindEFPropertyIncludeQueryTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task Include_collection_with_last_no_orderby(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Include_collection_with_last_no_orderby(async));
}

public partial class NorthwindStringIncludeQueryTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task Include_collection_with_last_no_orderby(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.Include_collection_with_last_no_orderby(async));
}

public partial class ComplexNavigationsTests
{
    // Not DnPDB: EF Core cannot translate these for any provider. The SQLite provider fails in the same way.
    public override Task GroupJoin_client_method_in_OrderBy(bool async) => Assert.ThrowsAsync<InvalidOperationException>(() => base.GroupJoin_client_method_in_OrderBy(async));
    public override Task Join_with_result_selector_returning_queryable_throws_validation_error(bool async) => Assert.ThrowsAsync<ArgumentException>(() => base.Join_with_result_selector_returning_queryable_throws_validation_error(async));
}

public partial class NorthwindBulkUpdatesTests
{
    [ConditionalTheory(Skip = "Deletes up to the first group without an order. DnPDB finds another one.")]
    public override Task Delete_Where_predicate_with_GroupBy_aggregate(bool async) => base.Delete_Where_predicate_with_GroupBy_aggregate(async);
}

public partial class FromSqlTests
{
    [ConditionalTheory(Skip = "Expects EF's exception. DnPDB's own comes first, and says which column does not exist.")]
    public override Task FromSqlRaw_queryable_simple_different_cased_columns_and_not_enough_columns_throws(bool async) => base.FromSqlRaw_queryable_simple_different_cased_columns_and_not_enough_columns_throws(async);

    [ConditionalTheory(Skip = "Needs stock levels that the suite's model does not have.")]
    public override Task FromSqlRaw_queryable_simple_projection_composed(bool async) => base.FromSqlRaw_queryable_simple_projection_composed(async);

    [ConditionalTheory(Skip = "DnPDB reads an INTEGER as decimal, so there is no error.")]
    public override Task Bad_data_error_handling_invalid_cast(bool async) => base.Bad_data_error_handling_invalid_cast(async);

    [ConditionalTheory(Skip = "DnPDB reads an INTEGER as decimal, so there is no error.")]
    public override Task Bad_data_error_handling_invalid_cast_projection(bool async) => base.Bad_data_error_handling_invalid_cast_projection(async);

    [ConditionalTheory(Skip = "Expects a string longer than DbParameter.Size to be cut off silently. DnPDB passes the whole value.")]
    public override Task Multiple_occurrences_of_FromSql_with_db_parameter_adds_two_parameters(bool async) => base.Multiple_occurrences_of_FromSql_with_db_parameter_adds_two_parameters(async);
}

public partial class TphInheritanceTests
{
    [ConditionalTheory(Skip = "The suite writes the name of the table without quotes, which ISO SQL reads as ANIMALS.")]
    public override Task Can_query_all_animal_views(bool async) => base.Can_query_all_animal_views(async);
}

public partial class OperatorsQueryTests
{
    // JSON columns are not supported, and say so
    public override Task Concat_and_json_scalar(bool async) => Assert.ThrowsAsync<NotSupportedException>(() => base.Concat_and_json_scalar(async));
}

public partial class MathTranslationsTests
{
    // Not in ISO SQL
    public override Task Acosh() => Assert.ThrowsAsync<InvalidOperationException>(() => base.Acosh());
    public override Task Asinh() => Assert.ThrowsAsync<InvalidOperationException>(() => base.Asinh());
    public override Task Atanh() => Assert.ThrowsAsync<InvalidOperationException>(() => base.Atanh());
}

public partial class ByteArrayTranslationsTests
{
    // ISO SQL cannot turn a byte into a number or back
    public override Task Contains_with_column() => Assert.ThrowsAsync<InvalidOperationException>(() => base.Contains_with_column());
    public override Task Contains_with_parameter() => Assert.ThrowsAsync<InvalidOperationException>(() => base.Contains_with_parameter());
    public override Task First() => Assert.ThrowsAsync<InvalidOperationException>(() => base.First());
    public override Task Index() => Assert.ThrowsAsync<InvalidOperationException>(() => base.Index());
}

public partial class StoreValueGenerationTests
{
    // One command for each row; see DnpModificationCommandBatchFactory
    protected override int ShouldExecuteInNumberOfCommands(EntityState firstOperationType, EntityState? secondOperationType, GeneratedValues generatedValues, bool withSameEntityType) =>
        secondOperationType == null ? 1 : 2;
}

public partial class NorthwindKeylessEntitiesQueryTests
{
    [ConditionalTheory(Skip = "Reads a table that the suite does not fill.")]
    public override Task KeylessEntity_with_nav_defining_query(bool async) => base.KeylessEntity_with_nav_defining_query(async);
}

public partial class TransactionTests
{
    // No System.Transactions, which EF reports
    public override Task SaveChanges_uses_ambient_transaction(bool async, AutoTransactionBehavior autoTransactionBehavior) =>
        Assert.ThrowsAsync<InvalidOperationException>(() => base.SaveChanges_uses_ambient_transaction(async, autoTransactionBehavior));
    public override Task SaveChanges_uses_enlisted_transaction(bool async, AutoTransactionBehavior autoTransactionBehavior) =>
        Assert.ThrowsAsync<InvalidOperationException>(() => base.SaveChanges_uses_enlisted_transaction(async, autoTransactionBehavior));
}

public partial class MiscellaneousTranslationsTests
{
    // Includes Convert.ToString(DateTime), whose text depends on the culture in .NET
    public override Task Convert_ToString() => Assert.ThrowsAsync<InvalidOperationException>(() => base.Convert_ToString());
}
