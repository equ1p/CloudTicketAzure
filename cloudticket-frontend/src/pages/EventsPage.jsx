import { Container, Row, Col, Form, InputGroup, Pagination } from 'react-bootstrap';
import { BsSearch, BsFilter } from 'react-icons/bs';
import { useState, useEffect, useMemo } from 'react';
import { useApi } from '../hooks/useApi';
import TicketCard from '../components/tickets/TicketCard';
import LoadingSpinner from '../components/common/LoadingSpinner';
import ErrorAlert from '../components/common/ErrorAlert';
import EmptyState from '../components/common/EmptyState';

const PAGE_SIZE = 12;
const SEARCH_DEBOUNCE_MS = 300;

export default function EventsPage() {
  const [search, setSearch] = useState('');
  const [debouncedSearch, setDebouncedSearch] = useState('');
  const [filter, setFilter] = useState('all');
  const [page, setPage] = useState(1);

  useEffect(() => {
    if (search === debouncedSearch) return;

    const timer = setTimeout(() => {
      setDebouncedSearch(search);
      setPage(1);
    }, SEARCH_DEBOUNCE_MS);

    return () => clearTimeout(timer);
  }, [search, debouncedSearch]);

  const url = useMemo(() => {
    const params = new URLSearchParams();
    params.set('page', String(page));
    params.set('pageSize', String(PAGE_SIZE));

    if (filter === 'available') {
      params.set('available', 'true');
    } else if (filter === 'sold') {
      params.set('available', 'false');
    }

    const trimmedSearch = debouncedSearch.trim();
    if (trimmedSearch) {
      params.set('search', trimmedSearch);
    }

    return `/tickets?${params.toString()}`;
  }, [page, filter, debouncedSearch]);

  const { data, loading, error, refetch } = useApi(url);

  const items = data?.items ?? [];
  const totalCount = data?.totalCount ?? 0;
  const totalPages = data?.totalPages ?? 0;

  const handleFilterChange = (e) => {
    setFilter(e.target.value);
    setPage(1);
  };

  const handlePageChange = (newPage) => {
    if (newPage < 1 || newPage > totalPages || newPage === page) return;
    setPage(newPage);
    window.scrollTo({ top: 0, behavior: 'smooth' });
  };

  const pageNumbers = useMemo(() => {
    if (totalPages <= 1) return [];
    const start = Math.max(1, page - 2);
    const end = Math.min(totalPages, page + 2);
    const pages = [];
    for (let i = start; i <= end; i += 1) {
      pages.push(i);
    }
    return pages;
  }, [page, totalPages]);

  return (
    <Container className="py-4">
      <div className="mb-4">
        <h1 className="fw-bold">Events</h1>
        <p className="text-muted">
          Showing {items.length} of {totalCount} events
        </p>
      </div>

      <Row className="mb-4 g-3">
        <Col md={8}>
          <InputGroup>
            <InputGroup.Text className="bg-white">
              <BsSearch />
            </InputGroup.Text>
            <Form.Control
              placeholder="Search by event name..."
              value={search}
              onChange={(e) => setSearch(e.target.value)}
            />
          </InputGroup>
        </Col>
        <Col md={4}>
          <InputGroup>
            <InputGroup.Text className="bg-white">
              <BsFilter />
            </InputGroup.Text>
            <Form.Select
              value={filter}
              onChange={handleFilterChange}
            >
              <option value="all">All Tickets</option>
              <option value="available">Available Only</option>
              <option value="sold">Sold Only</option>
            </Form.Select>
          </InputGroup>
        </Col>
      </Row>

      {loading ? (
        <LoadingSpinner text="Loading events..." />
      ) : error ? (
        <ErrorAlert message={error} onRetry={refetch} />
      ) : items.length === 0 ? (
        <EmptyState
          title="No events found"
          description="Try adjusting your search or filter"
        />
      ) : (
        <>
          <Row className="g-4">
            {items.map((ticket) => (
              <Col key={ticket.id} sm={6} lg={4}>
                <TicketCard ticket={ticket} />
              </Col>
            ))}
          </Row>

          {totalPages > 1 && (
            <div className="d-flex justify-content-center mt-4">
              <Pagination className="mb-0">
                <Pagination.First
                  disabled={page <= 1}
                  onClick={() => handlePageChange(1)}
                />
                <Pagination.Prev
                  disabled={page <= 1}
                  onClick={() => handlePageChange(page - 1)}
                />
                {pageNumbers[0] > 1 && <Pagination.Ellipsis disabled />}
                {pageNumbers.map((pageNumber) => (
                  <Pagination.Item
                    key={pageNumber}
                    active={pageNumber === page}
                    onClick={() => handlePageChange(pageNumber)}
                  >
                    {pageNumber}
                  </Pagination.Item>
                ))}
                {pageNumbers[pageNumbers.length - 1] < totalPages && (
                  <Pagination.Ellipsis disabled />
                )}
                <Pagination.Next
                  disabled={page >= totalPages}
                  onClick={() => handlePageChange(page + 1)}
                />
                <Pagination.Last
                  disabled={page >= totalPages}
                  onClick={() => handlePageChange(totalPages)}
                />
              </Pagination>
            </div>
          )}
        </>
      )}
    </Container>
  );
}
